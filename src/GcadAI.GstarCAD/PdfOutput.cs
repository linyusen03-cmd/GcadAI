#if GCADAI_CONTROLLED
using System.Text;
using System.Text.RegularExpressions;
using GcadAI.Core;
using GcadAI.Operations;
using GcadAI.Protocol;
using Gssoft.Gscad.ApplicationServices;
using Gssoft.Gscad.DatabaseServices;
using Gssoft.Gscad.Geometry;
using Gssoft.Gscad.PlottingServices;
using App = Gssoft.Gscad.ApplicationServices.Core.Application;
using NativeType = Gssoft.Gscad.DatabaseServices.PlotType;

namespace GcadAI.GstarCAD;

// One PDF per request. Page order, orientation, scale and plotting style are
// part of the signed-off plan. Physical printers are never accepted.
internal sealed partial class CadDispatcher
{
    private sealed record Sheet(string Code, string TitleHandle, string Layout, string LayoutHandle, string Kind, string Media,
        bool Landscape, string Style, double? Scale, double[] Bounds, string? Frame);
    private sealed record PrintPlan(string Source, string Destination, string Stage, string Device, int Dbmod,
        string SourceHash, string Settings, string Content, Sheet[] Sheets)
    {
        public object Preview => new
        {
            dry_run = true, committed = false, mode = "plot_pdf", source = Source, destination = Destination,
            pending = Stage, source_dbmod = Dbmod, source_sha256 = SourceHash, device = Device, sheets = Sheets,
            settings_digest = Settings, model_digest = Content, affected_count = Sheets.Length, source_saved = false
        };
    }

    private sealed class PlotPage : IDisposable
    {
        public PlotInfo Info { get; } = new();
        private readonly PlotSettings settings;

        public PlotPage(Layout layout, Sheet sheet, string device, Point2d target)
        {
            settings = new PlotSettings(layout.ModelType);
            try
            {
                settings.CopyFrom(layout);
                var v = PlotSettingsValidator.Current;
                v.SetPlotConfigurationName(settings, device, null);
                v.RefreshLists(settings);
                v.SetCanonicalMediaName(settings, sheet.Media);
                v.SetPlotPaperUnits(settings, PlotPaperUnit.Millimeters);
                var size = settings.PlotPaperSize;
                Rejection.Require(size.X > 0 && size.Y > 0 && double.IsFinite(size.X + size.Y),
                    "BAD_MEDIA", "纸张尺寸无效。");
                bool turn = sheet.Landscape != (size.X > size.Y);
                v.SetPlotRotation(settings, turn ? PlotRotation.Degrees090 : PlotRotation.Degrees000);
                var w = sheet.Bounds;
                v.SetPlotWindowArea(settings, new Extents2d(w[0] - target.X, w[1] - target.Y,
                    w[2] - target.X, w[3] - target.Y));
                v.SetPlotType(settings, NativeType.Window);
                if (sheet.Scale is { } scale)
                {
                    v.SetUseStandardScale(settings, false);
                    v.SetCustomPrintScale(settings, new CustomScale(1, scale));
                }
                else
                {
                    v.SetUseStandardScale(settings, true);
                    v.SetStdScaleType(settings, StdScaleType.ScaleToFit);
                }
                v.SetPlotCentered(settings, true);
                settings.PlotPlotStyles = sheet.Style != "color";
                if (settings.PlotPlotStyles) v.SetCurrentStyleSheet(settings, sheet.Style);
                Rejection.Require(settings.CanonicalMediaName == sheet.Media &&
                    settings.PlotPlotStyles == (sheet.Style != "color") &&
                    (!settings.PlotPlotStyles || settings.CurrentStyleSheet == sheet.Style),
                    "PLOT_OVERRIDE", "未能设置指定纸型或打印样式。");
                Info.Layout = layout.ObjectId;
                Info.OverrideSettings = settings;
            }
            catch { Dispose(); throw; }
        }

        public void Validate(string device)
        {
            using var validator = new PlotInfoValidator { MediaMatchingPolicy = MatchingPolicy.MatchEnabled };
            validator.Validate(Info);
            Rejection.Require(Info.IsValidated && settings.PlotConfigurationName.Equals(device,
                StringComparison.OrdinalIgnoreCase) && settings.PlotType == NativeType.Window,
                "PLOT_CONFIGURATION", "浩辰拒绝 PDF 页面设置。");
        }

        public void Dispose()
        {
            Info.Dispose();
            settings.Dispose();
        }
    }

    private static string PlotSeal(Document doc, bool geometry)
    {
        var db = doc.Database;
        using var tr = db.TransactionManager.StartTransaction();
        var layouts = (DBDictionary)tr.GetObject(db.LayoutDictionaryId, OpenMode.ForRead);
        var pages = new SortedDictionary<string, string>(StringComparer.Ordinal);
        var data = new SortedDictionary<long, string>();
        foreach (DBDictionaryEntry kv in layouts)
        {
            var l = (Layout)tr.GetObject(kv.Value, OpenMode.ForRead);
            pages.Add(l.LayoutName, Wire.Digest(new
            {
                l.LayoutName, l.TabOrder, l.ModelType, l.PlotConfigurationName, l.CanonicalMediaName,
                l.CurrentStyleSheet, l.PlotPlotStyles, l.PlotPaperUnits, l.PlotRotation,
                paper = l.PlotPaperSize.ToArray(),
                l.PlotCentered, l.PlotType, l.UseStandardScale, l.StdScaleType, origin = l.PlotOrigin.ToArray(),
                custom = new[] { l.CustomPrintScale.Numerator, l.CustomPrintScale.Denominator },
                window = new[] { l.PlotWindowArea.MinPoint.ToArray(), l.PlotWindowArea.MaxPoint.ToArray() }
            }));
            if (!geometry) continue;
            var c = new DrawingContext(doc, tr, new Obj { ["document_id"] = "pdf",
                ["space"] = l.ModelType ? "Model" : l.LayoutName });
            foreach (ObjectId id in c.Owner)
            {
                if (id.IsNull || id.IsErased) continue;
                Rejection.Require(data.Count < 250000, "SCAN_LIMIT", "出图核对超过 25 万个图元。");
                var e = c.Read<Entity>(id);
                data.Add(id.Handle.Value, e is Viewport v ? Wire.Digest(new
                {
                    v.Layer, v.Locked, v.TwistAngle, v.On, v.ViewHeight, center = v.ViewCenter.ToArray(),
                    anchor = v.CenterPoint.ToArray(), direction = v.ViewDirection.ToArray(),
                    target = v.ViewTarget.ToArray(), v.CustomScale, v.Height, v.Width
                }) : Operations.Snapshot.EntityData(c, e).Str("etag"));
            }
        }
        tr.Commit();
        using var view = doc.Editor.GetCurrentView();
        var implied = doc.Editor.SelectImplied();
        using var selection = implied.Value;
        Rejection.Require(implied.Status is Gssoft.Gscad.EditorInput.PromptStatus.None or
            Gssoft.Gscad.EditorInput.PromptStatus.Error && selection == null,
            "SELECTION_ACTIVE", "请先取消预选集，再出图。");
        return geometry ? Wire.Digest(data) : Wire.Digest(new
        {
            pages, doc.Name, db.Filename, layout = App.GetSystemVariable("CTAB"), db.TileMode,
            bg = Sys("BACKGROUNDPLOT"), ucs = doc.Editor.CurrentUserCoordinateSystem.ToArray(),
            view.Height, view.Width, center = view.CenterPoint.ToArray(), target = view.Target.ToArray(),
            view.ViewTwist, currentLayer = db.Clayer.Handle.Value
        });
    }

    private static Layout FindSheet(Database db, Transaction tr, string name)
    {
        var dict = (DBDictionary)tr.GetObject(db.LayoutDictionaryId, OpenMode.ForRead);
        Rejection.Require(dict.Contains(name), "UNKNOWN_LAYOUT", "缺少指定布局。");
        var l = (Layout)tr.GetObject(dict.GetAt(name), OpenMode.ForRead);
        Rejection.Require(l.LayoutName == name && l.ModelType == (name == "Model"), "WRONG_SPACE", "布局身份不符。");
        return l;
    }

    private static double[] Border(Database db, Transaction tx, Layout layout, string key)
    {
        var h = DrawingContext.HandleValue(key);
        Rejection.Require(db.TryGetObjectId(new Handle(h), out var id) && !id.IsNull && id.IsValid && !id.IsErased,
            "UNKNOWN_FRAME", "图框不存在。");
        var p = tx.GetObject(id, OpenMode.ForRead) as Polyline;
        Rejection.Require(p != null && p.OwnerId == layout.BlockTableRecordId && p.Closed && p.NumberOfVertices == 4 &&
            p.Visible && p.Normal.IsEqualTo(Vector3d.ZAxis), "UNKNOWN_FRAME", "图框必须为指定空间的闭合矩形。");
        var pts = Enumerable.Range(0, 4).Select(i => p!.GetPoint2dAt(i)).ToArray();
        var xs = pts.Select(q => q.X).Distinct().Order().ToArray();
        var ys = pts.Select(q => q.Y).Distinct().Order().ToArray();
        Rejection.Require(xs.Length == 2 && ys.Length == 2 && pts.Distinct().Count() == 4 &&
            Enumerable.Range(0, 4).All(i => p!.GetBulgeAt(i) == 0 &&
                (pts[i].X == pts[(i+1)%4].X || pts[i].Y == pts[(i+1)%4].Y)),
            "BAD_FRAME", "仅支持不带圆弧的轴对齐图框。");
        return [xs[0], ys[0], xs[1], ys[1]];
    }

    private static string SheetNumber(Transaction tx, Layout layout, string code, string? title, double[] bounds)
    {
        // Check the printed space and rectangle, not just a label supplied by the caller.
        var paper = (BlockTableRecord)tx.GetObject(layout.BlockTableRecordId, OpenMode.ForRead);
        var matches = new List<string>();
        int count = 0;
        bool Plottable(Entity entity)
        {
            var layer = (LayerTableRecord)tx.GetObject(entity.LayerId, OpenMode.ForRead);
            return entity.Visible && layer.IsPlottable && !layer.IsOff && !layer.IsFrozen;
        }
        void Match(Entity e, string value)
        {
            if (value.Trim() != code || (title != null && title != e.Handle.ToString()) ||
                e.HasFields || !Plottable(e)) return;
            var ext = e.GeometricExtents;
            if (ext.MinPoint.X >= bounds[0] - 1e-6 && ext.MinPoint.Y >= bounds[1] - 1e-6 &&
                ext.MaxPoint.X <= bounds[2] + 1e-6 && ext.MaxPoint.Y <= bounds[3] + 1e-6)
                matches.Add(e.Handle.ToString());
        }
        foreach (ObjectId id in paper)
        {
            if (id.IsNull || id.IsErased) continue;
            Rejection.Require(++count <= 250000, "SCAN_LIMIT", "图号定位超出扫描上限。");
            if (id.ObjectClass.DxfName is not ("TEXT" or "MTEXT" or "INSERT")) continue;
            var e = (Entity)tx.GetObject(id, OpenMode.ForRead);
            if (e is DBText text) Match(text, text.TextString);
            else if (e is MText lines) Match(lines, lines.Text);
            else if (e is BlockReference block && Plottable(block))
            {
                foreach (ObjectId att in block.AttributeCollection)
                {
                    if (att.IsNull || att.IsErased) continue;
                    var a = (AttributeReference)tx.GetObject(att, OpenMode.ForRead);
                    if (!a.Invisible) Match(a, a.TextString);
                }
            }
        }
        Rejection.Require(matches.Count == 1, "SHEET_NUMBER",
            "出图区域内须唯一核实图号文字或可见属性。重号时请提供 title_handle。");
        return matches[0];
    }

    private PrintPlan PreparePdf(Document doc, DrawingState state, Request request)
    {
        RequireVersion(doc, state, request);
        var db = doc.Database;
        var p = Json.Import(request.Args!.Value);
        p.Only("document_id", "space", "if_revision", "expected_insunits", "device", "destination", "sheets");
        Rejection.Require(request.Method == "plot_pdf" && broker.Host.Controlled && !broker.InspectionOnly &&
            !db.IsPartiallyOpened && !doc.IsReadOnly && state.Unit == "mm" && (int)db.Insunits == p.Int("expected_insunits", 4, 4),
            "UNSUPPORTED_CONTEXT", "仅开放已核验的毫米制 DWG。");
        Rejection.Require(PlotFactory.ProcessPlotState == ProcessPlotState.NotPlotting, "PLOT_BUSY", "已有打印任务。");
        string dest = p.Str("destination", null, 460);
        PlainFilePath(dest, false, ".pdf");
        string stage = Path.Combine(Path.GetDirectoryName(dest)!, $"GcadAI-{request.PlanDigest()[..24]}-pending.pdf");
        Rejection.Require(!string.Equals(dest, stage, StringComparison.OrdinalIgnoreCase), "BAD_OUTPUT", "不能使用暂存路径。");
        PlainFilePath(stage, false, ".pdf");
        var validator = PlotSettingsValidator.Current;
        var device = PlotCatalog.Device(validator, p.Str("device"));
        var styles = validator.GetPlotStyleSheetList().Cast<string>().ToHashSet(StringComparer.Ordinal);
        var labels = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var specs = new List<Sheet>();
        using (var tr = db.TransactionManager.StartTransaction())
        {
            foreach (var row in p.Objects("sheets", 1, 50))
            {
                row.Only("code", "title_handle", "layout", "media", "orientation", "style", "scale", "window", "frame");
                string code = row.Str("code", null, 80);
                Rejection.Require(labels.Add(code), "DUPLICATE_SHEET", "图号重复。");
                var layout = FindSheet(db, tr, row.Str("layout"));
                // A paper session can publish an apparently valid PDF with no
                // contents for model-space windows. Do not change tabs implicitly.
                Rejection.Require(layout.ModelType == db.TileMode, "WRONG_PLOT_SPACE",
                    "模型出图请先激活模型空间，布局出图请先激活纸空间。一次请求不能混排两种空间。");
                string media = row.Str("media");
                string orientation = row.Str("orientation");
                Rejection.Require(orientation is "landscape" or "portrait", "BAD_MEDIA", "需指定横向或纵向。");
                string style = row.Str("style");
                Rejection.Require(style == "color" || (styles.Contains(style) && Path.GetFileName(style) == style &&
                    style.EndsWith(db.PlotStyleMode ? ".ctb" : ".stb", StringComparison.OrdinalIgnoreCase)),
                    "NO_PLOT_STYLE", "找不到匹配的打印样式。");
                Rejection.Require(!(row.Has("window") && row.Has("frame")), "BAD_WINDOW", "窗口和图框只能选一种。");
                string? frame = row.Has("frame") ? row.Str("frame") : null;
                double[] bounds;
                string kind;
                if (frame != null)
                {
                    kind = "frame";
                    bounds = Border(db, tr, layout, frame);
                }
                else if (row.Has("window"))
                {
                    kind = "window";
                    bounds = row.List("window", 4, 4).Select(x => Obj.Number(x, "window", -1e10, 1e10)).ToArray();
                }
                else
                {
                    Rejection.Require(!layout.ModelType, "BAD_WINDOW", "模型须明确指定窗口或图框。");
                    kind = "layout";
                    var paper = (BlockTableRecord)tr.GetObject(layout.BlockTableRecordId, OpenMode.ForRead);
                    var boxes = new List<Extents3d>();
                    foreach (ObjectId id in paper)
                    {
                        if (id.IsErased) continue;
                        var entity = (Entity)tr.GetObject(id, OpenMode.ForRead);
                        if (entity is Viewport || !entity.Visible) continue;
                        boxes.Add(entity.GeometricExtents);
                    }
                    Rejection.Require(boxes.Count > 0, "EMPTY_LAYOUT", "空布局需明确指定出图窗口。");
                    bounds = [boxes.Min(b => b.MinPoint.X), boxes.Min(b => b.MinPoint.Y),
                        boxes.Max(b => b.MaxPoint.X), boxes.Max(b => b.MaxPoint.Y)];
                }
                Rejection.Require(bounds.All(double.IsFinite) && bounds[0] < bounds[2] && bounds[1] < bounds[3],
                    "BAD_WINDOW", "无效的出图区域。");
                double? scale = row.Get("scale") is "fit" ? null : row.Num("scale", null, 0.00001, 1e8);
                string marker = SheetNumber(tr, layout, code,
                    row.Has("title_handle") ? row.Str("title_handle", null, 16) : null, bounds);
                var sheet = new Sheet(code, marker, layout.LayoutName, layout.Handle.ToString(), kind, media,
                    orientation == "landscape", style, scale, bounds, frame);
                using var probe = new PlotSettings(layout.ModelType);
                validator.SetPlotConfigurationName(probe, device, null);
                validator.RefreshLists(probe);
                Rejection.Require(validator.GetCanonicalMediaNameList(probe).Cast<string>().Contains(media),
                    "BAD_MEDIA", "设备不提供指定的标准纸型。");
                specs.Add(sheet);
            }
            tr.Commit();
        }
        return new PrintPlan(state.FullName, dest, stage, device, Sys("DBMOD"), FileHash(state.FullName),
            PlotSeal(doc, false), PlotSeal(doc, true), specs.ToArray());
    }

    private object PdfPreview(Document doc, DrawingState state, Request request) =>
        PreparePdf(doc, state, request).Preview;

    private static void PlotPages(Document doc, PrintPlan plan)
    {
        var pages = new List<PlotPage>();
        try
        {
            using (var tr = doc.Database.TransactionManager.StartTransaction())
            {
                using var view = doc.Editor.GetCurrentView();
                Rejection.Require(!view.PerspectiveEnabled && view.ViewDirection.IsEqualTo(Vector3d.ZAxis) &&
                    Math.Abs(view.ViewTwist) < 1e-9, "UNSUPPORTED_VIEW", "仅支持未扭转的俯视视图。");
                foreach (var sheet in plan.Sheets)
                {
                    var l = FindSheet(doc.Database, tr, sheet.Layout);
                    Rejection.Require(l.Handle.ToString() == sheet.LayoutHandle,
                        "STALE_PLAN", "出图所用布局已变更。");
                    var origin = l.ModelType && doc.Database.TileMode ? new Point2d(view.Target.X, view.Target.Y) : Point2d.Origin;
                    pages.Add(new PlotPage(l, sheet, plan.Device, origin));
                }
                tr.Commit();
            }
            foreach (var page in pages) page.Validate(plan.Device);
            using var engine = PlotFactory.CreatePublishEngine();
            engine.BeginPlot(null, null);
            try
            {
                engine.BeginDocument(pages[0].Info, doc.Name, null, 1, true, plan.Stage);
                try
                {
                    for (int i = 0; i < pages.Count; i++)
                    {
                        using var page = new PlotPageInfo();
                        engine.BeginPage(page, pages[i].Info, i == pages.Count - 1, null);
                        try
                        {
                            engine.BeginGenerateGraphics(null);
                            engine.EndGenerateGraphics(null);
                        }
                        finally { engine.EndPage(null); }
                    }
                }
                finally { engine.EndDocument(null); }
            }
            finally { engine.EndPlot(null); }
        }
        finally
        {
            foreach (var page in pages) page.Dispose();
        }
    }

    private object PublishPdf(Document doc, DrawingState state, Job job, string? approval)
    {
        PrintPlan plan;
        try { plan = PreparePdf(doc, state, job.Request); }
        catch (Fault e) { throw OperationError(e); }
        Rejection.Require(approval != null && job.Request.Approval?.PreviewDigest == approval &&
            Wire.Digest(plan.Preview) == approval && Check(job, ApplyCommand).State == state,
            "STALE_PLAN", "图纸、打印范围、样式或目录已变化。");
        log("pdf_begin", new { job.Request.RequestId, plan.Source, plan.Destination, plan.Stage, plan.Dbmod,
            pages = plan.Sheets.Length });
        job.BeginCommit();
        // Preserve the host's pre-existing dirty flags around a file-only plot.
        // Configuration is applied entirely to disposable overrides.
        Exception? plotFailure = null;
        doc.PushDbmod();
        try
        {
            // A native publish can initialize an inactive layout as a side effect.
            // Enclose those changes in a discard-only database transaction. The
            // file is still provisional until the independent checks below pass.
            using var guard = doc.Database.TransactionManager.StartTransaction();
            try { PlotPages(doc, plan); }
            finally { guard.Abort(); }
        }
        catch (Exception error) { plotFailure = error; }
        finally { doc.PopDbmod(); }
        var dbmod = Sys("DBMOD");
        var settings = PlotSeal(doc, false);
        var geometry = PlotSeal(doc, true);
        log("pdf_check", new { dbmod, settings, geometry, originalSettings = plan.Settings, content = plan.Content });
        Rejection.Require(ReferenceEquals(App.DocumentManager.MdiActiveDocument, doc) &&
            Binding.MatchesNamedDrawing(App.GetSystemVariable("DWGTITLED"), doc.Name, doc.Database.Filename, plan.Source) &&
            FileHash(plan.Source) == plan.SourceHash && dbmod == plan.Dbmod && settings == plan.Settings &&
            geometry == plan.Content && PlotFactory.ProcessPlotState == ProcessPlotState.NotPlotting,
            "PLOT_SOURCE_CHANGED", "出图后状态、图元或原文件变化，请保留现场核查。");
        if (plotFailure != null) System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(plotFailure).Throw();
        var hash = FileHash(plan.Stage, ".pdf");
        var file = new FileInfo(plan.Stage);
        Rejection.Require(file.Length is > 512 and <= 134217728, "PDF_INVALID", "文件长度异常。");
        string text = Encoding.Latin1.GetString(File.ReadAllBytes(plan.Stage));
        var entries = Regex.Matches(text, @"/Type\s*/Page\b", RegexOptions.CultureInvariant,
            TimeSpan.FromSeconds(3));
        int pages = entries.Count;
        Rejection.Require(text.StartsWith("%PDF-", StringComparison.Ordinal) &&
            text.AsSpan(Math.Max(0, text.Length - 1024)).Contains("%%EOF", StringComparison.Ordinal)
            && pages == plan.Sheets.Length, "PDF_INVALID", $"无法确认 PDF 完整性或页数 {pages}。");
        // The pinned DWG To PDF driver writes page dictionaries without object
        // compression. An empty output still has /MediaBox, /Type/Page and /VP,
        // but lacks /Contents. Reject it while it is only a staged file.
        foreach (Match entry in entries)
        {
            int start = text.LastIndexOf(" obj", entry.Index, StringComparison.Ordinal);
            int end = text.IndexOf("endobj", entry.Index, StringComparison.Ordinal);
            Rejection.Require(start >= 0 && end > start && end - start <= 1024 * 1024 &&
                Regex.IsMatch(text[start..end], @"/Contents\s*\[?\s*[1-9]\d*\s+\d+\s+R\b",
                    RegexOptions.CultureInvariant, TimeSpan.FromMilliseconds(200)),
                "PDF_EMPTY_PAGE", "检测到空白页或无法核实的内容流，未发布 PDF。");
        }
        PlainFilePath(plan.Destination, false, ".pdf");
        Rejection.Require(hash == FileHash(plan.Stage, ".pdf"), "PDF_CHANGED", "暂存文件有变化。");
        File.Move(plan.Stage, plan.Destination, overwrite: false);
        job.MarkCommitted();
        Rejection.Require(FileHash(plan.Destination, ".pdf") == hash, "PDF_CHANGED", "发布后的文件摘要不符。");
        return new
        {
            changed = false, verified = true, revision = Revision,
            receipt = new
            {
                mode = "plot_pdf", plan_id = job.Request.ValidationId, source = plan.Source, destination = plan.Destination,
                source_saved = false, disk_verified = true, dbmod_before = plan.Dbmod, dbmod_after = dbmod,
                sha256 = hash, pages, affected_count = pages, sheets = plan.Sheets, settings_preserved = true
            }
        };
    }
}
#endif

#if GCADAI_CONTROLLED
using GcadAI.Core;
using GcadAI.Operations;
using GcadAI.Protocol;
using Gssoft.Gscad.ApplicationServices;
using Gssoft.Gscad.DatabaseServices;
using Gssoft.Gscad.EditorInput;
using Gssoft.Gscad.Geometry;
using App = Gssoft.Gscad.ApplicationServices.Core.Application;

namespace GcadAI.GstarCAD;

internal sealed partial class CadDispatcher
{
    private sealed record VectorPlan(string Extension, string Source, string Destination, string Pending,
        string SourceHash, string SourceModel, int Dbmod, string Scope, ObjectId[] Ids, string Signature, object? View,
        WmfSourceText[] Texts)
    {
        public object Preview => new
        {
            dry_run = true, committed = false, format = Extension[1..], scope = Scope,
            mode = Extension == ".dxf" ? "export_dxf" : "export_wmf", source = Source, destination = Destination,
            pending = Pending, import_log = Extension == ".dxf" ? Pending + ".log" : null,
            affected_count = Ids.Length, handles = Ids.Select(id => id.Handle.ToString()).ToArray(),
            source_sha256 = SourceHash, source_dbmod = Dbmod, source_model_digest = SourceModel, model_digest = Signature,
            source_saved = false, changes_active_path = false, view = View,
            verification = Extension == ".dxf" ? "AC1021_DxfIn" : "WMF_records_and_text",
            text_check = Extension == ".wmf" ? new { count = Texts.Length, digest = Wire.Digest(Texts) } : null
        };
    }

    // Reuse the typed selection checks and multiset digest. A detached straight
    // leader has no attached text, external block, or dependent annotation.
    private static string VectorDigest(DrawingContext c, Entity[] entities)
    {
        try { return CheckedVectorDigest(c, entities); }
        catch (Fault error) when (error.Kind == "PROTECTED_OBJECT")
        {
            // Diagnose only a refused batch. Never expose the extended data itself.
            foreach (var e in entities)
            {
                using var data = e.XData;
                if (!e.IsAProxy && !e.HasFields && e.ExtensionDictionary.IsNull && data == null) continue;
                string reason = e.IsAProxy ? "代理对象" : e.HasFields ? "字段" :
                    !e.ExtensionDictionary.IsNull ? "扩展词典" :
                    data!.AsArray().Any(x => x.TypeCode == 1001 && x.Value is "ACAD") ? "ACAD 扩展数据" : "扩展数据";
                throw new Fault(error.Kind, $"对象 {e.Handle} ({e.GetType().Name}) 含{reason}，拒绝输出。");
            }
            throw new Fault(error.Kind, "选集依赖包含受保护对象。" + error.Message);
        }
    }

    private static string CheckedVectorDigest(DrawingContext c, Entity[] entities)
    {
        var ordinary = DescribeSelection(c, entities.Where(e => e is not Leader));
        var leaders = entities.OfType<Leader>().Select(l =>
        {
            BlockObjects.Plain(l);
            Rejection.Require(l.Annotation.IsNull && !l.IsSplined && l.NumVertices is >= 2 and <= 256 &&
                l.Normal.IsEqualTo(Vector3d.ZAxis) && l.Dimldrblk.IsNull && l.Dimscale > 0,
                "UNSUPPORTED_LEADER", "只支持无附加注释、无自定义箭头的平面折线引线。");
            var row = BlockObjects.Portable(c, l);
            var layer = DrawingContext.DescribeLayer(c.Layer(l.Layer));
            layer.Remove("handle");
            row["layer_record"] = layer;
            row["arrow_size"] = l.Dimasz;
            row["hook"] = l.HasHookLine;
            return row.Digest();
        }).Order(StringComparer.Ordinal).ToArray();
        return Wire.Digest(new { ordinary.Signature, leaders });
    }

    private static object WmfEnvironment(Document doc)
    {
        Rejection.Require(Sys("FILEDIA") == 0, "WMF_DIALOG", "当前配置可能弹出文件对话框，未改动系统设置。");
        var pick = doc.Editor.SelectImplied();
        using var implied = pick.Value;
        Rejection.Require(pick.Status is PromptStatus.None or PromptStatus.Error && implied == null &&
            Sys("PICKFIRST") == 1, "SELECTION_ACTIVE", "需空预选集。");
        using var v = doc.Editor.GetCurrentView();
        Rejection.Require(!v.PerspectiveEnabled && v.ViewDirection.GetNormal().IsEqualTo(Vector3d.ZAxis) &&
            Math.Abs(v.ViewTwist) < 1e-9, "UNSUPPORTED_VIEW", "仅允许无扭转的顶视图。");
        // These flags govern display when importing a metafile. Older hosts may
        // report them as booleans or omit them. Never infer the exported colours.
        static int? DisplayFlag(string name)
        {
            try
            {
                object value = App.GetSystemVariable(name);
                if (value is bool or short or int or byte or ushort)
                {
                    int n = Convert.ToInt32(value);
                    return n is 0 or 1 ? n : null;
                }
                return null;
            }
            catch (Exception ex) when (ex is Gssoft.Gscad.Runtime.Exception or ArgumentException
                or NotSupportedException or NotImplementedException) { return null; }
        }
        return new { center = v.CenterPoint.ToArray(), target = v.Target.ToArray(), v.Width, v.Height,
            filedia = 0, background = DisplayFlag("WMFBKGND"), foreground = DisplayFlag("WMFFOREGND") };
    }

    private static WmfSourceText[] WmfTextSources(DrawingContext c, Entity[] selected)
    {
        var texts = new List<WmfSourceText>();
        foreach (var entity in selected)
        {
            if (entity is BlockReference insert)
            {
                var def = c.Read<BlockTableRecord>(insert.BlockTableRecord);
                Rejection.Require(insert.AttributeCollection.Count == 0 &&
                    BlockObjects.Members(c, def).All(e => e is not DBText and not MText),
                    "WMF_TEXT_UNSUPPORTED", "块内文字或属性暂时无法逐条对照 WMF，未输出。");
            }
            Rejection.Require(entity is not MText, "WMF_TEXT_UNSUPPORTED", "多行文字暂时无法逐条核对，未输出。");
            if (entity is not DBText text) continue;
            string value = text.TextString;
            Rejection.Require(!string.IsNullOrEmpty(value) && !value.Any(char.IsControl) &&
                !value.Contains("%%", StringComparison.Ordinal) && !value.Contains("\\U+", StringComparison.OrdinalIgnoreCase),
                "WMF_TEXT_UNSUPPORTED", "空值、控制字符或特殊符号转义不在 WMF 文字核对范围内。");
            var record = c.Read<TextStyleTableRecord>(text.TextStyleId);
            var font = record.Font;
            var file = Path.GetFileName(record.FileName);
            Rejection.Require(!string.IsNullOrEmpty(file) && file.EndsWith(".ttf", StringComparison.OrdinalIgnoreCase) &&
                !file.Contains(':') && !string.IsNullOrEmpty(font.TypeFace) && !record.IsShapeFile &&
                string.IsNullOrEmpty(record.BigFontFileName), "WMF_FONT", "无法核对本机单字体 TTF 文件，未输出。");
            string installed = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Fonts), file!);
            Rejection.Require(File.Exists(installed) && !File.GetAttributes(installed).HasFlag(FileAttributes.ReparsePoint),
                "WMF_FONT", "本机没有可核对的已安装字体，未输出。");
            var typeface = new System.Windows.Media.GlyphTypeface(new Uri(installed));
            var families = typeface.FamilyNames.Values.Concat(typeface.Win32FamilyNames.Values)
                .Distinct(StringComparer.OrdinalIgnoreCase).Order(StringComparer.Ordinal).ToArray();
            Rejection.Require(families.Contains(font.TypeFace, StringComparer.OrdinalIgnoreCase)
                && value.All(ch => typeface.CharacterToGlyphMap.TryGetValue(ch, out ushort id) && id != 0),
                "WMF_FONT", "字体名称不符或存在缺字，未输出。");
            try
            {
                var codec = WmfTextProof.Codec(font.CharacterSet);
                Rejection.Require(codec.GetString(codec.GetBytes(value)) == value, "WMF_CHARSET", "文字无法无损编码。");
            }
            catch (ArgumentException)
            {
                throw new Rejection("WMF_CHARSET", $"文字 {text.Handle} 无法使用字体字符集 {font.CharacterSet} 无损输出。");
            }
            texts.Add(new WmfSourceText(value, families, font.CharacterSet));
        }
        return texts.ToArray();
    }

    private VectorPlan PlanVector(Document doc, DrawingState state, Request request)
    {
        RequireVersion(doc, state, request);
        var db = doc.Database;
        bool dxf = request.Method == "export_dxf";
        string ext = dxf ? ".dxf" : ".wmf";
        Rejection.Require((dxf || request.Method == "export_wmf") && broker.Host.Controlled && _fixtures == null &&
            state.IsModelSpace && !state.IsReadOnly && !broker.Blocked && !db.IsPartiallyOpened &&
            state.Unit is "mm" or "m", "SCOPE_DENIED", "要求完整、已绑定的模型空间。");
        if (dxf) Rejection.Require(App.IsQuiescent && doc.Editor.IsQuiescent &&
            db.GetSupportedDxfOutVersions().Contains(DwgVersion.AC1021), "DXF_CONTEXT", "要求空闲的 AC1021 输出环境。");
        var args = Json.Import(request.Args!.Value);
        args.Only("document_id", "space", "if_revision", "expected_insunits", "destination", "scope", "targets");
        var scope = args.Str("scope");
        Rejection.Require(scope is "model" or "selection" && args.Str("document_id") == state.DocumentId &&
            args.Int("expected_insunits", 1, 255) == (int)db.Insunits, "SCOPE_DENIED", "范围、图纸或单位不符。");
        var destination = args.Str("destination", null, 480);
        PlainFilePath(destination, false, ext);
        int mod = Sys("DBMOD");
        var hash = FileHash(state.FullName);
        var stamp = Stamp(db, doc);
        var code = Wire.Digest(new { hash, plan = request.PlanDigest() })[..24];
        string pending = Path.Combine(Path.GetDirectoryName(destination)!, $"GcadAI-{code}-pending{ext}");
        Rejection.Require(!string.Equals(destination, pending, StringComparison.OrdinalIgnoreCase) &&
            !App.DocumentManager.Cast<Document>().Any(d => string.Equals(d.Name, destination, StringComparison.OrdinalIgnoreCase)),
            "OUTPUT_EXISTS", "目标已打开或与暂存路径冲突。");
        PlainFilePath(pending, false, ext);
        if (dxf) PlainFilePath(pending + ".log", false, ".log");
        var view = dxf ? null : WmfEnvironment(doc);
        var plan = ReadTransaction(doc, tx =>
        {
            var c = new DrawingContext(doc, tx, args);
            var selected = BlockObjects.Targets(c, args, 10000);
            Rejection.Require(scope != "model" || selected.Length == stamp.Count,
                "PARTIAL_MODEL", "整模型输出需要显式列出全部模型图元。");
            return new VectorPlan(ext, state.FullName, destination, pending, hash, Wire.Digest(stamp),
                mod, scope, selected.Select(e => e.ObjectId).ToArray(), VectorDigest(c, selected), view,
                dxf ? [] : WmfTextSources(c, selected));
        });
        Rejection.Require(Sys("DBMOD") == mod && state.Revision == Revision, "STALE_READ", "预检时原图发生变化。");
        return plan;
    }

    private static void VerifyDxf(Database sample, Database source, VectorPlan plan)
    {
        Rejection.Require(sample.BlockTableId != source.BlockTableId && sample.Insunits == source.Insunits &&
            sample.Insbase.DistanceTo(Point3d.Origin) <= 1e-8, "DXF_MISMATCH", "旁库、单位或基点不一致。");
        using var tx = sample.TransactionManager.StartTransaction();
        var c = new DrawingContext(sample, tx);
        var entities = c.Owner.Cast<ObjectId>().Where(id => !id.IsErased).Take(plan.Ids.Length + 1)
            .Select(c.Read<Entity>).ToArray();
        Rejection.Require(entities.Length == plan.Ids.Length && VectorDigest(c, entities) == plan.Signature,
            "DXF_MISMATCH", "独立数据库中目标、几何或依赖不一致。");
        tx.Commit();
    }

    private object ExportDxf(Document doc, DrawingState state, Job job)
    {
        try
        {
            if (job.Request.Action == "validate")
            {
                var plan = PlanVector(doc, state, job.Request);
                Rejection.Require(Check(job).State == state, "STALE_READ", "预检时图纸变化。");
                return PlanResult(job.Request, state, plan.Preview);
            }
            Rejection.Require(job.Request.Action == "apply" && job.Request.Method == "export_dxf" &&
                job.Request.Approval != null, "APPROVAL_REQUIRED", "必须单独确认 DXF 输出。");
            _plans.Check(job.Request, state.Revision);
            using var locked = doc.LockDocument();
            Rejection.Require(Check(job).State == state, "STALE_PLAN", "取得文档锁后原图变化。");
            return WriteVector(doc, state, job, _plans.Consume(job.Request, state.Revision), true);
        }
        catch (Fault e) { throw OperationError(e); }
    }

    private object WmfPreview(Document doc, DrawingState state, Request request) =>
        PlanVector(doc, state, request).Preview;

    private object ExportWmf(Document doc, DrawingState state, Job job, string? approvedDigest)
    {
        try { return WriteVector(doc, state, job, approvedDigest, false); }
        catch (Fault e) { throw OperationError(e); }
    }

    private object WriteVector(Document doc, DrawingState state, Job job, string? digest, bool dxf)
    {
        var request = job.Request;
        var plan = PlanVector(doc, state, request);
        Rejection.Require(digest != null && digest == request.Approval?.PreviewDigest &&
            digest == Wire.Digest(plan.Preview) && plan.Extension == (dxf ? ".dxf" : ".wmf"),
            "STALE_PLAN", "原图、选集或目标文件变化。");
        var db = doc.Database;
        void Source()
        {
            Rejection.Require(Check(job, dxf ? "" : ApplyCommand).State == state && Sys("DBMOD") == plan.Dbmod &&
                FileHash(plan.Source) == plan.SourceHash && db.TransactionManager.NumberOfActiveTransactions == 0 &&
                Wire.Digest(Stamp(db, doc)) == plan.SourceModel &&
                (dxf || Wire.Digest(WmfEnvironment(doc)) == Wire.Digest(plan.View)),
                "VECTOR_MISMATCH", "原图、选择、设置或当前视图发生变化。");
        }
        void Begin()
        {
            Source();
            PlainFilePath(plan.Pending, false, plan.Extension);
            PlainFilePath(plan.Destination, false, plan.Extension);
            log("vector_begin", new { request.RequestId, plan.Source, plan.Pending, plan.Destination });
            job.BeginCommit();
        }
        _undo.Clear();
        _proof = null;
        Source();
        job.CheckCancellation();
        object? records = null;
        string hash;
        if (dxf)
        {
            using var ids = new ObjectIdCollection(plan.Ids);
            using var slice = db.Wblock(ids, Point3d.Origin);
            Rejection.Require(slice.BlockTableId != db.BlockTableId, "WRONG_DATABASE", "未取得独立数据库。");
            slice.Insunits = db.Insunits;
            slice.Insbase = Point3d.Origin;
            VerifyDxf(slice, db, plan);
            Begin();
            slice.DxfOut(plan.Pending, 16, DwgVersion.AC1021);
            hash = FileHash(plan.Pending, plan.Extension);
            PlainFilePath(plan.Pending + ".log", false, ".log");
            using var disk = new Database(false, true);
            disk.DxfIn(plan.Pending, plan.Pending + ".log");
            VerifyDxf(disk, db, plan);
        }
        else
        {
            using var set = SelectionSet.FromObjectIds(plan.Ids);
            Rejection.Require(set.Count == plan.Ids.Length && set.GetObjectIds().ToHashSet().SetEquals(plan.Ids),
                "SELECTION_MISMATCH", "原生选择集不匹配。");
            Begin();
            doc.Editor.Command("_.WMFOUT", plan.Pending, set, "");
            hash = FileHash(plan.Pending, plan.Extension);
            records = ReadWmfRecords(plan.Pending, plan.Texts);
        }
        Source();
        PlainFilePath(plan.Destination, false, plan.Extension);
        Rejection.Require(FileHash(plan.Pending, plan.Extension) == hash, "VECTOR_MISMATCH", "暂存件变化。");
        File.Move(plan.Pending, plan.Destination, overwrite: false);
        job.MarkCommitted();
        Rejection.Require(FileHash(plan.Destination, plan.Extension) == hash, "VECTOR_MISMATCH", "文件摘要不符。");
        Source();
        return new
        {
            verified = true, changed = false, revision = Revision,
            receipt = new
            {
                mode = request.Method, plan_id = request.ValidationId, source = plan.Source,
                destination = plan.Destination, sha256 = hash, source_saved = false,
                source_sha256_before = plan.SourceHash, dbmod_before = plan.Dbmod, dbmod_after = Sys("DBMOD"),
                model_digest = plan.Signature, affected_count = plan.Ids.Length,
                disk_verified = true, geometry_verified = dxf, records, scope = plan.Scope
            }
        };
    }

    private static object ReadWmfRecords(string file, WmfSourceText[] expected)
    {
        using var stream = File.OpenRead(file);
        using var r = new BinaryReader(stream);
        Rejection.Require(stream.Length is >= 24 and <= 33554432, "WMF_SIZE", "WMF 文件长度超限。");
        bool placeable = r.ReadUInt32() == 0x9AC6CDD7;
        stream.Position = 0;
        if (placeable)
        {
            int checksum = 0;
            for (int i = 0; i < 11; i++) checksum ^= r.ReadUInt16();
            Rejection.Require(checksum == 0, "WMF_HEADER", "WMF 定位头校验失败。");
        }
        long remaining = stream.Length - stream.Position;
        Rejection.Require(r.ReadUInt16() is 1 or 2 && r.ReadUInt16() == 9 && r.ReadUInt16() is 0x100 or 0x300 &&
            r.ReadUInt32() * 2L == remaining, "WMF_HEADER", "WMF 文件头不匹配。");
        var proof = new WmfTextProof(r.ReadUInt16());
        uint max = r.ReadUInt32();
        r.ReadUInt16();
        int vector = 0, bitmap = 0, text = 0, count = 0;
        while (stream.Position + 6 <= stream.Length && ++count <= 200000)
        {
            long at = stream.Position;
            uint size = r.ReadUInt32();
            int fn = r.ReadUInt16();
            Rejection.Require(size >= 3 && size <= max && at + 2L * size <= stream.Length,
                "WMF_RECORD", "记录边界不匹配。");
            if (fn == 0)
            {
                Rejection.Require(size == 3 && stream.Position == stream.Length && vector + text > 0,
                    "WMF_EMPTY", "未找到有效的图形或文字记录。");
                proof.Verify(expected);
                return new { placeable, count, vector, text, bitmap, text_verified = true };
            }
            proof.Observe(r, fn, checked((int)(size * 2 - 6)));
            if (fn is 0x0213 or 0x0324 or 0x0325 or 0x0538 or 0x0418 or 0x041B or 0x061C or 0x0817 or 0x081A or 0x0830)
                vector++;
            if (fn is 0x0521 or 0x0A32) text++;
            if (fn is 0x0922 or 0x0B23 or 0x0D33 or 0x0940 or 0x0B41 or 0x0F43) bitmap++;
            stream.Position = at + 2L * size;
        }
        throw new Rejection("WMF_EOF", "WMF 缺少结束记录或记录数超限。");
    }
}
#endif

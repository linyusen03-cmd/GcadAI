using System.Buffers.Binary;
using GcadAI.Core;
using GcadAI.Protocol;
using Gssoft.Gscad.ApplicationServices;
using Gssoft.Gscad.DatabaseServices;
using Gssoft.Gscad.Geometry;
using Gssoft.Gscad.PlottingServices;
using App = Gssoft.Gscad.ApplicationServices.Core.Application;
using Graphics = Gssoft.Gscad.GraphicsSystem;

namespace GcadAI.GstarCAD;

internal static class PlotPreview
{
    private const string Device = "PublishToWeb PNG.pc3";

    public static object Export(Document doc, Job job, string root)
    {
        Binding.RequirePlotCopy(doc.IsReadOnly, Convert.ToInt32(App.GetSystemVariable("DBMOD")));
        Rejection.Require(PlotFactory.ProcessPlotState == ProcessPlotState.NotPlotting,
            "PLOT_BUSY", "已有打印任务。");
        var before = EnvironmentDigest(doc);
        try
        {
            if ((Convert.ToInt32(App.GetSystemVariable("DBMOD")) & 1) != 0)
                return Plot(doc, job, root);
            return RenderModel(doc, job, root);
        }
        finally
        {
            try
            {
                if (EnvironmentDigest(doc) != before)
                    throw new InvalidDataException("Document or view state changed during plot.");
            }
            catch (Exception e) { throw new PreviewStateException(e); }
        }
    }

    // Never clear DBMOD, reset the view or replace a user's selection to make the
    // check pass. Keep the actual state available for independent investigation.
    private static string EnvironmentDigest(Document doc)
    {
        var db = doc.Database;
        Rejection.Require(ReferenceEquals(App.DocumentManager.MdiActiveDocument, doc) && doc.IsActive &&
            db.TileMode && db.TransactionManager.NumberOfActiveTransactions == 0,
            "PREVIEW_ENVIRONMENT", "无法核对原图模型空间或事务状态。");
        using var view = doc.Editor.GetCurrentView();
        var selection = doc.Editor.SelectImplied();
        using var set = selection.Value;
        Rejection.Require(selection.Status switch
        {
            Gssoft.Gscad.EditorInput.PromptStatus.OK => set != null,
            Gssoft.Gscad.EditorInput.PromptStatus.None or Gssoft.Gscad.EditorInput.PromptStatus.Error => set == null,
            _ => false
        }, "PREVIEW_ENVIRONMENT", "无法核对原图预选集。");
        using var tx = db.TransactionManager.StartTransaction();
        var model = (BlockTableRecord)tx.GetObject(db.CurrentSpaceId, OpenMode.ForRead);
        var layout = (Layout)tx.GetObject(model.LayoutId, OpenMode.ForRead);
        var layers = (LayerTable)tx.GetObject(db.LayerTableId, OpenMode.ForRead);
        var entries = new List<object>();
        foreach (ObjectId id in layers)
        {
            if (id.IsErased) continue;
            var layer = (LayerTableRecord)tx.GetObject(id, OpenMode.ForRead);
            entries.Add(new
            {
                handle = layer.Handle.Value,
                layer.Name,
                layer.IsLocked,
                layer.IsFrozen,
                layer.IsOff,
                layer.IsHidden,
                layer.IsPlottable,
                lineType = layer.LinetypeObjectId.Handle.Value,
                layer.LineWeight,
                color = layer.Color.ColorIndex
            });
        }
        string digest = Wire.Digest(new
        {
            doc.Name,
            db.Filename,
            doc.IsReadOnly,
            db.Insunits,
            current = db.Clayer.Handle.Value,
            dbmod = App.GetSystemVariable("DBMOD"),
            layout.LayoutName,
            layout.PlotConfigurationName,
            layout.CanonicalMediaName,
            layout.PlotType,
            entries,
            view.Width,
            view.Height,
            view.ViewTwist,
            view.PerspectiveEnabled,
            center = view.CenterPoint.ToArray(),
            direction = view.ViewDirection.ToArray(),
            target = view.Target.ToArray(),
            ucs = doc.Editor.CurrentUserCoordinateSystem.ToArray(),
            selected = set?.GetObjectIds().Select(id => id.Handle.Value).Order().ToArray() ?? [],
            background = App.GetSystemVariable("BACKGROUNDPLOT")
        });
        tx.Commit();
        return digest;
    }

    private static string NewPath(string root)
    {
        var folder = Directory.CreateDirectory(Path.Combine(root, "sandbox", "previews"));
        Rejection.Require(!folder.Attributes.HasFlag(FileAttributes.ReparsePoint),
            "BAD_OUTPUT", "预览目录不能为重定向目录。");
        return Path.Combine(folder.FullName, $"{Guid.NewGuid():N}.png");
    }

    // Render the native model into a private device, never the on-screen viewport.
    // The publish engine changes a clean drawing's DBMOD even in an aborted transaction.
    private static object RenderModel(Document doc, Job job, string root)
    {
        var w = job.Request.Window!;
        _ = Window(doc, w);
        var path = NewPath(root);
        const int width = 1600, height = 1200;
        double scale = Math.Max((w[2] - w[0]) / width, (w[3] - w[1]) / height);
        var center = new Point3d((w[0] + w[2]) / 2, (w[1] + w[3]) / 2, 0);
        using var descriptor = new Graphics.KernelDescriptor();
        var kernel = Graphics.Manager.AcquireGraphicsKernel(descriptor)
            ?? throw new Rejection("NO_DEVICE", "未能取得原生图形内核。");
        try
        {
            var manager = doc.GraphicsManager;
            using var device = manager.CreateAutoCADOffScreenDevice(kernel)
                ?? throw new Rejection("NO_DEVICE", "原生离屏设备不可用。");
            device.BackgroundColor = System.Drawing.Color.Black;
            // Color.GetColorValue(index, background) is a stub in 26.2.0.1226.
            var palette = new System.Drawing.Color[256];
            for (short i = 1; i < palette.Length; i++)
                palette[i] = Gssoft.Gscad.Colors.Color.FromColorIndex(Gssoft.Gscad.Colors.ColorMethod.ByAci, i).ColorValue;
            palette[0] = System.Drawing.Color.Black;
            palette[7] = System.Drawing.Color.White;
            device.SetLogicalPalette(palette);
            using var model = manager.CreateAutoCADModel(kernel);
            using var view = manager.CreateView(device);
            using var tr = doc.Database.TransactionManager.StartTransaction();
            var space = (BlockTableRecord)tr.GetObject(doc.Database.CurrentSpaceId, OpenMode.ForRead);
            if (view.Device == null)
                Rejection.Require(device.Add(view), "NO_DEVICE", "离屏设备无法绑定视图。");
            try
            {
                device.OnSize(new System.Drawing.Size(width, height));
                view.ViewportExtents = new Extents2d(0, 0, width, height);
                view.SetView(center + Vector3d.ZAxis * 1000, center, Vector3d.YAxis, width * scale, height * scale);
                Rejection.Require(view.Add(space, model), "NO_PREVIEW", "无法绑定原生模型。");
                view.Invalidate();
                device.Invalidate();
                device.Update();
                var pixel = center.TransformBy(view.WorldToDeviceMatrix);
                Rejection.Require(Math.Abs(pixel.X - width / 2) <= 1 && Math.Abs(pixel.Y - height / 2) <= 1,
                    "BAD_PREVIEW", $"原生视窗中心与窗口不符 {pixel} / {view.ViewportExtents}。");
                using var bitmap = view.GetSnapshot(new System.Drawing.Rectangle(0, 0, width, height));
                Rejection.Require(bitmap != null && bitmap.Width == width && bitmap.Height == height,
                    "NO_PREVIEW", "离屏图像无效。");
                Rejection.Require(HasContent(bitmap!), "EMPTY_PREVIEW", "所选窗口没有可见内容，未输出空白图。");
                job.BeginExport();
                using var file = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None);
                bitmap!.Save(file, System.Drawing.Imaging.ImageFormat.Png);
            }
            finally
            {
                view.EraseAll();
                device.EraseAll();
            }
            tr.Commit();
        }
        finally { Graphics.Manager.ReleaseGraphicsKernel(kernel); }
        return CheckPng(path, "GstarCAD GraphicsSystem", job);
    }

    private static bool HasContent(System.Drawing.Bitmap image)
    {
        var bounds = new System.Drawing.Rectangle(0, 0, image.Width, image.Height);
        var bits = image.LockBits(bounds, System.Drawing.Imaging.ImageLockMode.ReadOnly,
            System.Drawing.Imaging.PixelFormat.Format32bppArgb);
        try
        {
            var row = new int[bounds.Width];
            int first = System.Runtime.InteropServices.Marshal.ReadInt32(bits.Scan0);
            for (int y = 0; y < bounds.Height; y++)
            {
                System.Runtime.InteropServices.Marshal.Copy(bits.Scan0 + bits.Stride * y, row, 0, row.Length);
                foreach (int value in row)
                    if (((first ^ value) & 0xffffff) != 0) return true;
            }
            return false;
        }
        finally { image.UnlockBits(bits); }
    }

    private static object Plot(Document doc, Job job, string root)
    {
        var path = NewPath(root);
        var window = Window(doc, job.Request.Window!);
        using var settings = new PlotSettings(true);
        using var info = new PlotInfo();
        ObjectId layoutId;
        using (var tr = doc.Database.TransactionManager.StartTransaction())
        {
            var model = (BlockTableRecord)tr.GetObject(doc.Database.CurrentSpaceId, OpenMode.ForRead);
            var layout = (Layout)tr.GetObject(model.LayoutId, OpenMode.ForRead);
            Rejection.Require(layout.ModelType, "WRONG_SPACE", "预览仅支持模型空间。");
            settings.CopyFrom(layout);
            layoutId = model.LayoutId;
            info.Layout = layoutId;
            tr.Commit();
        }

        var validator = PlotSettingsValidator.Current;
        string? device = validator.GetPlotDeviceList().Cast<string>()
            .FirstOrDefault(d => d.Equals(Device, StringComparison.OrdinalIgnoreCase));
        if (device == null) throw new Rejection("NO_DEVICE", $"找不到 {Device}。");
        validator.SetPlotConfigurationName(settings, device, null);
        validator.RefreshLists(settings);
        var media = validator.GetCanonicalMediaNameList(settings).Cast<string>().ToArray();
        var preferred = new[] { (1920, 1080), (1600, 1200), (1280, 1024), (1024, 768) };
        var selection = preferred.Select(pair => media.FirstOrDefault(m => m.Contains(pair.Item1.ToString())
            && m.Contains(pair.Item2.ToString()))).FirstOrDefault(m => m != null);
        if (selection != null) validator.SetCanonicalMediaName(settings, selection);
        validator.SetPlotWindowArea(settings, window);
        validator.SetPlotType(settings, Gssoft.Gscad.DatabaseServices.PlotType.Window);
        validator.SetUseStandardScale(settings, true);
        validator.SetStdScaleType(settings, StdScaleType.ScaleToFit);
        validator.SetPlotCentered(settings, true);
        info.OverrideSettings = settings;
        using var verifier = new PlotInfoValidator { MediaMatchingPolicy = MatchingPolicy.MatchEnabled };
        verifier.Validate(info);
        // 26.2.0.1226 throws inside PlotInfo.ValidatedSettings's wrapper constructor.
        // Verify the owned override, the accepted plot info, and a file-only destination.
        Rejection.Require(info.IsValidated && info.Layout == layoutId
            && Device.Equals(settings.PlotConfigurationName, StringComparison.OrdinalIgnoreCase)
            && settings.PlotType == Gssoft.Gscad.DatabaseServices.PlotType.Window && !File.Exists(path),
            "WRONG_DEVICE", "未能验证 PNG 输出设备。");
        job.BeginExport();
        using (var engine = PlotFactory.CreatePublishEngine())
        {
            engine.BeginPlot(null, null);
            try
            {
                engine.BeginDocument(info, doc.Name, null, 1, true, path);
                try
                {
                    using var page = new PlotPageInfo();
                    engine.BeginPage(page, info, true, null);
                    try
                    {
                        engine.BeginGenerateGraphics(null);
                        engine.EndGenerateGraphics(null);
                    }
                    finally { engine.EndPage(null); }
                }
                finally { engine.EndDocument(null); }
            }
            finally { engine.EndPlot(null); }
        }

        return CheckPng(path, device, job);
    }

    private static object CheckPng(string path, string device, Job job)
    {
        Rejection.Require(File.Exists(path), "NO_PREVIEW", "输出结束后没有发现预期 PNG 文件。");
        using var file = File.OpenRead(path);
        Span<byte> header = stackalloc byte[24];
        file.ReadExactly(header);
        Span<byte> end = stackalloc byte[12];
        file.Seek(-12, SeekOrigin.End);
        file.ReadExactly(end);
        Rejection.Require(header.StartsWith(new byte[] { 137, 80, 78, 71, 13, 10, 26, 10 })
            && header[12..16].SequenceEqual("IHDR"u8) && end[4..8].SequenceEqual("IEND"u8),
            "BAD_PREVIEW", "原生预览文件不完整。");
        return new
        {
            path,
            width = BinaryPrimitives.ReadInt32BigEndian(header[16..20]),
            height = BinaryPrimitives.ReadInt32BigEndian(header[20..24]),
            bytes = file.Length,
            device,
            window = job.Request.Window
        };
    }

    private static Extents2d Window(Document doc, double[] w)
    {
        using var view = doc.Editor.GetCurrentView();
        Rejection.Require(!view.PerspectiveEnabled && view.ViewDirection.GetNormal().IsEqualTo(Vector3d.ZAxis)
            && Math.Abs(view.ViewTwist) < 1e-10, "UNSUPPORTED_VIEW", "请使用未旋转的俯视图。");
        // With the top view untwisted, DCS axes coincide with WCS axes about the view target.
        return new Extents2d(w[0] - view.Target.X, w[1] - view.Target.Y,
            w[2] - view.Target.X, w[3] - view.Target.Y);
    }
}

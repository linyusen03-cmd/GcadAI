using Gssoft.Gscad.ApplicationServices;
using Gssoft.Gscad.DatabaseServices;
using Gssoft.Gscad.Geometry;
using App = Gssoft.Gscad.ApplicationServices.Core.Application;

namespace GcadAI.Lab;

public sealed partial class Entry
{
    // A is never opened for write. Build both paper layouts in an independent,
    // disposable C database without changing the application's working database.
    private object CreateViewportFixture(string path, Document active, bool useModel, bool initiallyUnlocked)
    {
        Check(Paths.Equals(path, fixtures["C"]) && !hashes.ContainsKey(path) && App.DocumentManager.Count == 1,
            "VIEWPORT_TARGET");
        void Source()
        {
            RequireA(active, active.Database);
            RequireBlankSource(active);
            Verify(fixtures["A"]);
        }
        Source();
        RequireAbsent(path);
        Plain(folder);
        string temp = Path.Combine(folder, $"views-{Guid.NewGuid():N}.dwg");
        RequireAbsent(temp);
        string[] layouts;
        using (var side = new Database(false, true))
        {
            side.ReadDwgFile(fixtures["A"], FileOpenMode.OpenForReadAndAllShare, false, "");
            side.CloseInput(true);
            Check(side.BlockTableId != active.Database.BlockTableId && side.LayoutDictionaryId != active.Database.LayoutDictionaryId
                && side.TileMode && side.Insunits == UnitsValue.Millimeters, "WRONG_DATABASE");
            using (var tx = side.TransactionManager.StartTransaction())
            {
                var model = (BlockTableRecord)tx.GetObject(SymbolUtilityServices.GetBlockModelSpaceId(side), OpenMode.ForWrite);
                Check(!model.Cast<ObjectId>().Any(id => !id.IsErased), "NONEMPTY_MODEL");
                var first = SymbolUtilityServices.GetBlockPaperSpaceId(side);
                var pages = ViewportPages(side, tx).OrderByDescending(p => p.BlockTableRecordId == first)
                    .ThenBy(p => p.TabOrder).ToList();
                Check(pages.Count is 1 or 2 && pages[0].BlockTableRecordId == first, "UNEXPECTED_PAPER_COUNT");
                if (pages.Count == 1)
                {
                    var bt = (BlockTable)tx.GetObject(side.BlockTableId, OpenMode.ForWrite);
                    var extra = new BlockTableRecord();
                    try
                    {
                        int n = 0;
                        while (bt.Has("*Paper_Space" + n)) n++;
                        extra.Name = "*Paper_Space" + n;
                        bt.Add(extra);
                        tx.AddNewlyCreatedDBObject(extra, true);
                    }
                    finally { if (extra.ObjectId.IsNull) extra.Dispose(); }
                    var paper = new Layout();
                    try
                    {
                        paper.LayoutName = "M3-PORTRAIT";
                        paper.AddToLayoutDictionary(side, extra.ObjectId);
                        tx.AddNewlyCreatedDBObject(paper, true);
                        paper.TabOrder = 2;
                        pages.Add(paper);
                    }
                    finally { if (paper.ObjectId.IsNull) paper.Dispose(); }
                }
                layouts = pages.Select(p => p.LayoutName).ToArray();
                for (int i = 0; i < pages.Count; i++)
                {
                    var layout = (Layout)tx.GetObject(pages[i].ObjectId, OpenMode.ForWrite);
                    var owner = (BlockTableRecord)tx.GetObject(layout.BlockTableRecordId, OpenMode.ForWrite);
                    Check(owner.IsLayout && owner.LayoutId == layout.ObjectId && owner.ObjectId != model.ObjectId, "PAPER_OWNER");
                    var objects = owner.Cast<ObjectId>().Where(id => !id.IsErased).ToArray();
                    Check(objects.Length <= 2 && objects.All(id => tx.GetObject(id, OpenMode.ForRead) is Viewport),
                        "UNEXPECTED_PAPER_OBJECT");
                    int w = i == 0 ? 420 : 297, h = i == 0 ? 297 : 420, x = i * 600;
                    if (objects.Length == 0)
                    {
                        // Layout.Initialize throws NotImplementedYet in 26.2. The first
                        // viewport in a fresh, empty paper record represents paper itself.
                        // Never replace or edit an existing paper viewport.
                        using var paperView = new Viewport();
                        paperView.SetDatabaseDefaults(side);
                        owner.AppendEntity(paperView);
                        tx.AddNewlyCreatedDBObject(paperView, true);
                        paperView.CenterPoint = new Point3d(w / 2d, h / 2d, 0);
                        paperView.Width = w;
                        paperView.Height = h;
                        paperView.ViewCenter = new Point2d(w / 2d, h / 2d);
                        paperView.ViewHeight = h;
                        objects = owner.Cast<ObjectId>().Where(id => !id.IsErased).ToArray();
                        Check(objects.Length == 1 && objects[0] == paperView.ObjectId, "PAPER_VIEWPORT_CREATION");
                    }
                    Check(objects.Length is 1 or 2, "NO_PAPER_VIEWPORT");
                    SheetFrame(side, tx, model, i, x, w, h, false);
                    SheetFrame(side, tx, owner, i, 0, w, h, true);
                    Viewport vp;
                    if (objects.Length == 2)
                    {
                        var native = layout.GetViewports();
                        Check(native.Count == 2 && native[0] == objects[0] && native[1] == objects[1],
                            "UNCERTAIN_PAPER_VIEWPORT");
                        vp = (Viewport)tx.GetObject(native[1], OpenMode.ForWrite);
                    }
                    else
                    {
                        vp = new Viewport();
                        try
                        {
                            vp.SetDatabaseDefaults(side);
                            owner.AppendEntity(vp);
                            tx.AddNewlyCreatedDBObject(vp, true);
                        }
                        finally { if (vp.ObjectId.IsNull) vp.Dispose(); }
                    }
                    vp.Locked = false;
                    vp.CenterPoint = new Point3d(w / 2d, h / 2d + 7, 0);
                    vp.Width = w - 36;
                    vp.Height = h - 54;
                    vp.ViewDirection = Vector3d.ZAxis;
                    vp.ViewTarget = Point3d.Origin;
                    vp.TwistAngle = 0;
                    vp.ViewCenter = new Point2d(x + w / 2d, h / 2d);
                    vp.CustomScale = 0.7;
                    vp.On = true;
                    vp.Locked = i == 0 && !initiallyUnlocked;
                }
                tx.Commit();
            }
            side.TileMode = useModel;
            Check(side.CurrentSpaceId == (useModel ? SymbolUtilityServices.GetBlockModelSpaceId(side) :
                SymbolUtilityServices.GetBlockPaperSpaceId(side)), "PLOT_SPACE");
            Source();
            RequireAbsent(temp);
            side.SaveAs(temp, DwgVersion.AC1032);
        }
        Source();
        var sha256 = Digest(temp);
        RequireAbsent(path);
        File.Move(temp, path, overwrite: false);
        Check(Digest(path) == sha256, "CHANGED");
        using (var file = File.Open(path + ".sha256", FileMode.CreateNew, FileAccess.Write, FileShare.None))
            file.Write(System.Text.Encoding.ASCII.GetBytes(sha256));
        hashes.Add(path, sha256);
        return new { path, sha256, sheets = new[]
        {
            new { layout = layouts[0], sheet = "M3-01", model = new[]{0, 0, 420, 297}, paper = new[]{0, 0, 420, 297} },
            new { layout = layouts[1], sheet = "M3-02", model = new[]{600, 0, 897, 420}, paper = new[]{0, 0, 297, 420} }
        }};
    }

    private static IEnumerable<Layout> ViewportPages(Database db, Transaction tx)
    {
        var dict = (DBDictionary)tx.GetObject(db.LayoutDictionaryId, OpenMode.ForRead);
        foreach (DBDictionaryEntry e in dict)
        {
            var paper = (Layout)tx.GetObject(e.Value, OpenMode.ForRead);
            if (!paper.ModelType) yield return paper;
        }
    }

    private static void SheetFrame(Database db, Transaction tx, BlockTableRecord owner, int i, int x, int w, int h, bool paper)
    {
        void Add(Entity e, int color)
        {
            try
            {
                e.SetDatabaseDefaults(db);
                e.ColorIndex = color;
                owner.AppendEntity(e);
                tx.AddNewlyCreatedDBObject(e, true);
            }
            finally { if (e.ObjectId.IsNull) e.Dispose(); }
        }
        var border = new Polyline(4);
        border.AddVertexAt(0, new Point2d(x, 0), 0, 0, 0);
        border.AddVertexAt(1, new Point2d(x + w, 0), 0, 0, 0);
        border.AddVertexAt(2, new Point2d(x + w, h), 0, 0, 0);
        border.AddVertexAt(3, new Point2d(x, h), 0, 0, 0);
        border.Closed = true;
        Add(border, 7);
        Add(new DBText { Position = new Point3d(x + 14, 10, 0), Height = 6, TextString = $"M3-0{i + 1}" }, 7);
        string title = i == 0 ? "支架横向布置" : "支架纵向布置";
        Add(new DBText { Position = new Point3d(x + 72, 10, 0), Height = 5,
            TextString = title + (paper ? "  布局" : "  模型") }, 7);
        Add(new Line(new Point3d(x + 8, 24, 0), new Point3d(x + w - 8, 24, 0)), i == 0 ? 1 : 3);
        Add(new Line(new Point3d(x + 8, h - 8, 0), new Point3d(x + w - 8, h - 8, 0)), i == 0 ? 3 : 1);
        if (paper) return;
        Add(new Circle(new Point3d(x + w / 2d, h / 2d, 0), Vector3d.ZAxis, i == 0 ? 38 : 50), i == 0 ? 1 : 3);
        Add(new Line(new Point3d(x + 24, 38, 0), new Point3d(x + w - 24, h - 32, 0)), i == 0 ? 3 : 1);
    }

    private static object AuditViewports(Document doc)
    {
        var db = doc.Database;
        int mod = Sys("DBMOD");
        string current = (string)App.GetSystemVariable("CTAB");
        Check(db.TransactionManager.NumberOfActiveTransactions == 0, "OUTER_TRANSACTION");
        using var tx = db.TransactionManager.StartTransaction();
        object Inspect(BlockTableRecord owner, Layout? layout)
        {
            var objects = new List<object>();
            foreach (ObjectId id in owner)
            {
                if (id.IsErased) continue;
                Check(objects.Count < 64, "UNEXPECTED_OBJECTS");
                var e = (Entity)tx.GetObject(id, OpenMode.ForRead);
                object shape = e switch
                {
                    DBText text => new { text = text.TextString, position = text.Position.ToArray(), height = text.Height },
                    Line line => new { start = line.StartPoint.ToArray(), end = line.EndPoint.ToArray() },
                    Circle circle => new { center = circle.Center.ToArray(), radius = circle.Radius },
                    Polyline poly => new { closed = poly.Closed, vertices = Enumerable.Range(0, poly.NumberOfVertices)
                        .Select(j => poly.GetPoint3dAt(j).ToArray()).ToArray() },
                    Viewport vp => new { number = vp.Number, on = vp.On, locked = vp.Locked, center = vp.CenterPoint.ToArray(),
                        width = vp.Width, height = vp.Height, view_center = vp.ViewCenter.ToArray(), view_height = vp.ViewHeight,
                        custom_scale = vp.CustomScale, direction = vp.ViewDirection.ToArray(), view_target = vp.ViewTarget.ToArray(),
                        twist_angle = vp.TwistAngle * (180 / Math.PI) },
                    _ => throw new InvalidDataException("UNEXPECTED_GEOMETRY")
                };
                objects.Add(new { handle = e.Handle.ToString(), type = e.GetType().Name, e.Layer, color = e.ColorIndex, shape });
            }
            return new
            {
                name = layout?.LayoutName ?? "Model", handle = layout?.Handle.ToString(), owner = owner.Handle.ToString(),
                active = owner.ObjectId == db.CurrentSpaceId, objects,
                paperSize = layout?.PlotPaperSize.ToArray(), media = layout?.CanonicalMediaName,
                rotation = layout?.PlotRotation.ToString(), device = layout?.PlotConfigurationName,
                style = layout?.CurrentStyleSheet, plotStyles = layout?.PlotPlotStyles
            };
        }
        var model = Inspect((BlockTableRecord)tx.GetObject(SymbolUtilityServices.GetBlockModelSpaceId(db), OpenMode.ForRead), null);
        var pages = ViewportPages(db, tx).OrderBy(p => p.TabOrder).Select(p =>
            Inspect((BlockTableRecord)tx.GetObject(p.BlockTableRecordId, OpenMode.ForRead), p)).ToArray();
        tx.Abort();
        Check(ReferenceEquals(doc, App.DocumentManager.MdiActiveDocument) && mod == Sys("DBMOD")
            && current == (string)App.GetSystemVariable("CTAB"), "AUDIT_CHANGED");
        return new { path = doc.Name, dbmod = mod, current, cvport = Sys("CVPORT"), model, pages };
    }
}

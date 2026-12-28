using Gssoft.Gscad.DatabaseServices;
using Gssoft.Gscad.Geometry;
using Document = Gssoft.Gscad.ApplicationServices.Document;
using RXObject = Gssoft.Gscad.Runtime.RXObject;

namespace GcadAI.Lab;

public sealed partial class Entry
{
    // Run only from the authenticated Idle dispatcher. Each sample gets its own
    // copy in memory. Never install a side database as the working database.
    private object ApiProbe(Document doc)
    {
        var live = doc.Database;
        var results = new Dictionary<string, object>();
        void Guard()
        {
            RequireA(doc, live);
            RequireBlankSource(doc);
        }

        void Sample(string key, Action<Database, Transaction, Dictionary<string, object>> sample)
        {
            Guard();
            var data = new Dictionary<string, object>();
            using (var db = new Database(false, true))
            {
                db.ReadDwgFile(fixtures["A"], FileOpenMode.OpenForReadAndAllShare, false, "");
                db.CloseInput(true);
                Check(db.BlockTableId != live.BlockTableId && db.LayoutDictionaryId != live.LayoutDictionaryId
                      && db.DimStyleTableId != live.DimStyleTableId && db.Tablestyle != live.Tablestyle
                      && db.Insunits == UnitsValue.Millimeters, "UNSAFE_SIDE_DATABASE");
                using (var tx = db.TransactionManager.StartTransaction())
                {
                    try
                    {
                        sample(db, tx, data);
                        data["completed"] = true;
                    }
                    catch (Exception ex) when (ex is not OutOfMemoryException and not AccessViolationException)
                    {
                        data["completed"] = false;
                        data["error"] = ex is Gssoft.Gscad.Runtime.Exception cad
                            ? cad.ErrorStatus.ToString() : ex.GetType().Name;
                    }
                    finally { tx.Abort(); }
                }
                Check(db.TransactionManager.NumberOfActiveTransactions == 0, "ROLLBACK_UNKNOWN");
            }
            Guard();
            results.Add(key, data);
        }

        Sample("O02", (db, _, data) =>
        {
            data["dxfVersions"] = db.GetSupportedDxfOutVersions().Select(v => v.ToString()).ToArray();
        });
        Sample("Q05", (_, _, data) =>
        {
            // No OLE object access, instantiation, activation or link resolution.
            data["dxfName"] = RXObject.GetClass(typeof(Ole2Frame)).DxfName;
        });
        Sample("D05", ProbeDimension);
        Sample("O03", ProbeViewport);
        Sample("O04", ProbePlotCopy);
        Sample("T01_T02_T03", ProbeTable);
        return new { fixture = hashes[fixtures["A"]], dbmodAfter = Sys("DBMOD"), results };
    }

    private static void ProbeDimension(Database db, Transaction tx, Dictionary<string, object> data)
    {
        // Negative control only. No endpoint references are supplied.
        var model = (BlockTableRecord)tx.GetObject(SymbolUtilityServices.GetBlockModelSpaceId(db), OpenMode.ForWrite);
        data["dimAssoc"] = db.DimAssoc;
        data["step"] = "geometry";
        using var edge = new Line(Point3d.Origin, new Point3d(100, 0, 0));
        edge.SetDatabaseDefaults(db);
        model.AppendEntity(edge);
        tx.AddNewlyCreatedDBObject(edge, true);
        using var dim = new AlignedDimension();
        dim.SetDatabaseDefaults(db);
        dim.DimensionStyle = db.Dimstyle;
        dim.XLine1Point = edge.StartPoint;
        dim.XLine2Point = edge.EndPoint;
        dim.DimLinePoint = new Point3d(50, 10, 0);
        dim.DimensionText = "";
        model.AppendEntity(dim);
        tx.AddNewlyCreatedDBObject(dim, true);
        data["step"] = "measurement";
        data["before"] = dim.Measurement;
        edge.EndPoint = new Point3d(120, 0, 0);
        data["edgeLength"] = edge.Length;
        data["after"] = dim.Measurement;
        data["definitionX"] = dim.XLine2Point.X;
        data["step"] = "reactors";
        using var reactors = dim.GetPersistentReactorIds();
        data["reactorCount"] = reactors?.Count ?? 0;
        data["step"] = "constraintDependency";
        data["hasConstraintDependency"] = !AssocDimDependencyBodyBase.GetFromEntity(dim.ObjectId).IsNull;
    }

    private static void ProbeViewport(Database db, Transaction tx, Dictionary<string, object> data)
    {
        var paper = (BlockTableRecord)tx.GetObject(SymbolUtilityServices.GetBlockPaperSpaceId(db), OpenMode.ForWrite);
        data["step"] = "append";
        using var viewport = new Viewport();
        viewport.SetDatabaseDefaults(db);
        paper.AppendEntity(viewport);
        tx.AddNewlyCreatedDBObject(viewport, true);
        viewport.CenterPoint = new Point3d(90, 70, 0);
        viewport.Width = 120;
        viewport.Height = 60;
        viewport.Locked = true;
        bool locked = viewport.Locked;
        data["lockedBefore"] = locked;
        data["step"] = "adjust";
        try
        {
            viewport.Locked = false;
            data["lockedDuring"] = viewport.Locked;
            viewport.ViewCenter = new Point2d(320, 210);
            viewport.CustomScale = 0.02;
        }
        finally
        {
            viewport.Locked = locked;
            data["lockedAfter"] = viewport.Locked;
        }
        data["paperCenter"] = viewport.CenterPoint.ToArray();
        data["viewCenter"] = viewport.ViewCenter.ToArray();
        data["scale"] = viewport.CustomScale;
        data["viewHeight"] = viewport.ViewHeight;
    }

    private static void ProbePlotCopy(Database db, Transaction tx, Dictionary<string, object> data)
    {
        var paper = (BlockTableRecord)tx.GetObject(SymbolUtilityServices.GetBlockPaperSpaceId(db), OpenMode.ForRead);
        var layout = (Layout)tx.GetObject(paper.LayoutId, OpenMode.ForRead);
        static object Snapshot(PlotSettings settings) => new
        {
            rotation = settings.PlotRotation.ToString(),
            styles = settings.PlotPlotStyles,
            device = settings.PlotConfigurationName,
            media = settings.CanonicalMediaName,
            sheet = settings.CurrentStyleSheet
        };
        data["step"] = "copy";
        using var copy = new PlotSettings(false);
        copy.CopyFrom(layout);
        data["before"] = Snapshot(layout);
        data["step"] = "adjust";
        try
        {
            copy.PlotPlotStyles = !layout.PlotPlotStyles;
            PlotSettingsValidator.Current.SetPlotRotation(copy, layout.PlotRotation == PlotRotation.Degrees090
                ? PlotRotation.Degrees000 : PlotRotation.Degrees090);
            data["temporary"] = Snapshot(copy);
        }
        finally
        {
            copy.CopyFrom(layout);
            data["restored"] = Snapshot(copy);
            data["layoutAfter"] = Snapshot(layout);
        }
    }

    private static void ProbeTable(Database db, Transaction tx, Dictionary<string, object> data)
    {
        var model = (BlockTableRecord)tx.GetObject(SymbolUtilityServices.GetBlockModelSpaceId(db), OpenMode.ForWrite);
        data["step"] = "size";
        using var table = new Table();
        table.SetDatabaseDefaults(db);
        table.TableStyle = db.Tablestyle;
        table.SetSize(3, 3);
        table.Position = new Point3d(10, 100, 0);
        table.SetRowHeight(20);
        table.SetColumnWidth(40);
        table.Rows[2].Height = 25;
        table.Columns[1].Width = 50;
        data["step"] = "merge";
        if (table.Cells[0, 0].IsMerged == true)
            table.UnmergeCells(table.Cells[0, 0].GetMergeRange());
        table.MergeCells(CellRange.Create(table, 0, 0, 0, 1));
        table.Cells[0, 0].TextString = "材料表";
        table.Cells[2, 0].TextString = "Q355C";
        var cell = table.Cells[2, 1];
        cell.TextString = "12 mm";
        data["step"] = "format";
        cell.Alignment = CellAlignment.MiddleRight;
        cell.TextHeight = 3.5;
        data["step"] = "layout";
        table.GenerateLayout();
        model.AppendEntity(table);
        tx.AddNewlyCreatedDBObject(table, true);
        table.RecomputeTableBlock(true);
        data["step"] = "read";
        var range = table.Cells[0, 1].GetMergeRange();
        data["merge"] = new[] { range.TopRow, range.LeftColumn, range.BottomRow, range.RightColumn };
        data["style"] = table.TableStyleName;
        data["height"] = table.Rows[2].Height;
        data["width"] = table.Columns[1].Width;
        data["title"] = table.Cells[0, 0].TextString;
        data["text"] = cell.TextString;
        data["empty"] = string.IsNullOrEmpty(table.Cells[2, 2].TextString);
        data["alignment"] = cell.Alignment?.ToString() ?? "";
        data["textHeight"] = cell.TextHeight ?? 0;
        data["step"] = "clone";
        using var copy = (Table)table.Clone();
        copy.Position = new Point3d(210, 100, 0);
        model.AppendEntity(copy);
        tx.AddNewlyCreatedDBObject(copy, true);
        static object Graphics(Table source, Table duplicate)
        {
            var sourceBlock = source.BlockTableRecord;
            var copyBlock = duplicate.BlockTableRecord;
            return new
            {
                source = sourceBlock.IsNull ? null : sourceBlock.Handle.ToString(),
                copy = copyBlock.IsNull ? null : copyBlock.Handle.ToString()
            };
        }
        data["graphicsBeforeEdit"] = Graphics(table, copy);
        copy.Cells[2, 1].TextString = "13 mm";
        copy.RecomputeTableBlock(true);
        data["copyPosition"] = copy.Position.ToArray();
        data["copyText"] = copy.Cells[2, 1].TextString;
        data["copyOther"] = copy.Cells[2, 0].TextString;
        data["copyTitle"] = copy.Cells[0, 0].TextString;
        data["copyMerged"] = copy.Cells[0, 1].IsMerged == true;
        data["sourceText"] = table.Cells[2, 1].TextString;
        data["sourcePosition"] = table.Position.ToArray();
        data["step"] = "graphics";
        data["graphics"] = Graphics(table, copy);
        data["step"] = "cellState";
        var merged = table.Cells[0, 1];
        data["covered"] = new { merged.TextString, merged.IsEmpty, merged.IsFormatEditable };
        var blank = table.Cells[2, 2];
        data["blank"] = new
        {
            type = blank.DataType?.DataType.ToString(),
            contentTypes = blank.ContentTypes.ToString(),
            count = blank.Contents.Count,
            blank.IsEmpty
        };
        data["step"] = "cellExtents";
        using var points = table.Cells[2, 1].GetExtents();
        data["corners"] = points.Cast<Point3d>().Select(p => p.ToArray()).ToArray();
        data["step"] = "outerExtents";
        using var outer = new Point3dCollection();
#pragma warning disable CS0618
        table.GetCellExtents(2, 1, true, outer);
#pragma warning restore CS0618
        data["outer"] = outer.Cast<Point3d>().Select(p => p.ToArray()).ToArray();
    }
}

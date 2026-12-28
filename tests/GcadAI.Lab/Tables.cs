using Gssoft.Gscad.ApplicationServices;
using Gssoft.Gscad.DatabaseServices;
using Gssoft.Gscad.Geometry;
using App = Gssoft.Gscad.ApplicationServices.Core.Application;

namespace GcadAI.Lab;

public sealed partial class Entry
{
    // Independent, overlapping model and layout samples, deliberately sharing
    // WCS coordinates. No product code or mutations in the user's database.
    private static void TablePair(Database db, Transaction tr, BlockTableRecord model)
    {
        Check(db.Insunits == UnitsValue.Millimeters && db.TileMode, "TABLE_UNITS");
        var paper = (BlockTableRecord)tr.GetObject(SymbolUtilityServices.GetBlockPaperSpaceId(db), OpenMode.ForWrite);
        Check(paper.IsLayout && paper.ObjectId != model.ObjectId, "PAPER_SPACE");
        foreach (var (owner, title, value) in new[] { (model, "模型材料表", "120 mm"), (paper, "布局材料表", "240 mm") })
        {
            using var table = new Table();
            table.SetDatabaseDefaults(db);
            table.TableStyle = db.Tablestyle;
            table.SetSize(4, 4);
            table.Position = new Point3d(10, 110, 0);
            if (table.Cells[0, 0].IsMerged == true) table.UnmergeCells(table.Cells[0, 0].GetMergeRange());
            table.SetRowHeight(17);
            table.SetColumnWidth(39);
            table.MergeCells(CellRange.Create(table, 0, 0, 0, 3));
            table.Cells[0, 0].TextString = title;
            table.Cells[1, 0].TextString = "编号";
            table.Cells[1, 1].TextString = "规格";
            table.Cells[1, 2].TextString = "长度";
            table.Cells[1, 3].TextString = "备注";
            table.Cells[2, 0].TextString = "P-001";
            table.Cells[2, 1].TextString = "Q355C";
            table.Cells[2, 2].TextString = value;
            table.Cells[2, 2].Alignment = CellAlignment.MiddleRight;
            table.Cells[2, 2].TextHeight = 3.5;
            table.Cells[3, 0].TextString = "P-002";
            table.GenerateLayout();
            owner.AppendEntity(table);
            tr.AddNewlyCreatedDBObject(table, true);
            table.RecomputeTableBlock(true);
        }
    }

    private static object AuditTables(Document doc)
    {
        int mark = Sys("DBMOD");
        var db = doc.Database;
        Check(db.TransactionManager.NumberOfActiveTransactions == 0, "OUTER_TRANSACTION");
        var result = new List<object>();
        using var tr = db.TransactionManager.StartTransaction();
        var model = SymbolUtilityServices.GetBlockModelSpaceId(db);
        foreach (ObjectId ownerId in new[] { model, SymbolUtilityServices.GetBlockPaperSpaceId(db) })
        {
            var owner = (BlockTableRecord)tr.GetObject(ownerId, OpenMode.ForRead);
            var layout = (Layout)tr.GetObject(owner.LayoutId, OpenMode.ForRead);
            foreach (ObjectId id in owner)
            {
                if (id.IsErased || tr.GetObject(id, OpenMode.ForRead) is not Table table) continue;
                Check(table.Rows.Count <= 64 && table.Columns.Count <= 32 && result.Count < 8, "AUDIT_BOUNDS");
                var grid = new List<object>();
                for (int row = 0; row < table.Rows.Count; row++)
                for (int column = 0; column < table.Columns.Count; column++)
                {
                    var cell = table.Cells[row, column];
                    int[]? merge = null;
                    if (cell.IsMerged == true)
                    {
                        var range = cell.GetMergeRange();
                        merge = [range.TopRow, range.LeftColumn, range.BottomRow, range.RightColumn];
                    }
                    grid.Add(new
                    {
                        row, column, text = cell.TextString ?? "", merge,
                        alignment = cell.Alignment?.ToString(), height = cell.TextHeight, style = cell.Style
                    });
                }
                result.Add(new
                {
                    space = ownerId == model ? "Model" : layout.LayoutName,
                    active = db.CurrentSpaceId == ownerId,
                    handle = table.Handle.ToString(), position = table.Position.ToArray(), layer = table.Layer,
                    graphics = table.BlockTableRecord.IsNull ? null : table.BlockTableRecord.Handle.ToString(),
                    tableStyle = table.TableStyleName, rows = table.Rows.Count, columns = table.Columns.Count,
                    rowHeights = Enumerable.Range(0, table.Rows.Count).Select(i => table.Rows[i].Height).ToArray(),
                    columnWidths = Enumerable.Range(0, table.Columns.Count).Select(i => table.Columns[i].Width).ToArray(),
                    grid
                });
            }
        }
        tr.Commit();
        Check(mark == Sys("DBMOD") && doc.IsActive && ReferenceEquals(App.DocumentManager.MdiActiveDocument, doc), "TABLE_STATE");
        return new { path = doc.Name, currentLayout = App.GetSystemVariable("CTAB"), dbmod = mark, tables = result };
    }
}

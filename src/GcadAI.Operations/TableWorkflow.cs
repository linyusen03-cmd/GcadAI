using System.Text.Json;
using Gssoft.Gscad.ApplicationServices;
using Gssoft.Gscad.DatabaseServices;
using static GcadAI.Operations.DrawingContext;

namespace GcadAI.Operations;

internal static class TableWorkflow
{
    internal static JsonElement Read(Document doc, Transaction tx, JsonElement args)
    {
        var p = Json.Import(args);
        p.Only("document_id", "space", "handle", "table_range");
        var c = new DrawingContext(doc, tx, p);
        var table = FindTable(c, HandleValue(p.Str("handle")));
        var range = p.Has("table_range") ? p.Map("table_range") : new Obj();
        var data = Capture(c, table, range);
        data["insunits"] = (int)c.Db.Insunits;
        return Json.Export(data);
    }

    internal static IPreparedWrite Prepare(Document doc, Transaction tx, string method, JsonElement args)
    {
        var p = Json.Import(args);
        if (p.Get("if_revision") is not long revision || revision < 0)
            throw Fault.Invalid("Specify the source drawing revision as an integer.");
        var c = new DrawingContext(doc, tx, p);
        if (doc.IsReadOnly) throw new Fault("READ_ONLY", "Drawing is read-only.");
        if (c.Db.IsPartiallyOpened || c.Db.CurrentSpaceId != c.Owner.ObjectId)
            throw new Fault("WRONG_SPACE", "Use the current space of a fully opened drawing.");
        if (p.Int("expected_insunits", 1, 255) != (int)c.Db.Insunits)
            throw new Fault("UNIT_MISMATCH", "Check drawing units before preparing a table.");
        return new TableWrite(c, method, p);
    }

    internal static Table FindTable(DrawingContext c, long handle) =>
        c.Find(handle) as Table ?? throw new Fault("NOT_FOUND", $"Native table {handle:X} missing from {c.Space}.");

    // The edit token covers every cell, its address, the layout and the native
    // appearance (including borders). Never issue an edit token for a partial scan.
    internal static Obj Capture(DrawingContext c, Table table, Obj? range = null)
    {
        int nr = table.Rows.Count, nc = table.Columns.Count;
        if (nr < 1 || nc < 1) throw new Fault("PROTECTED_OBJECT", "Table has no cells.");
        range ??= new Obj();
        range.Only("row", "column", "rows", "columns");
        int firstRow = range.Int("row", 0, nr - 1, 0), firstCol = range.Int("column", 0, nc - 1, 0);
        int rows = range.Int("rows", 1, nr - firstRow, nr - firstRow);
        int cols = range.Int("columns", 1, nc - firstCol, nc - firstCol);
        bool full = (long)nr * nc <= 10000;
        var scan = full ? new Obj() : range;
        var grid = Snapshot.TableGrid(table, scan);
        var values = (string[][])grid["values"];
        var formats = (Obj[][])Snapshot.TableFormats(table, scan, true)["values"];
        var data = Snapshot.EntityData(c, table, false);
        Angles.Export(data);
        data["document_id"] = c.DocId;
        data["space"] = c.Space;
        data["table_style_handle"] = Hex(table.TableStyle.Handle);
        data["normal"] = Coordinates.XYZ(table.Normal);
        data["direction"] = Coordinates.XYZ(table.Direction);
        data["row_heights"] = grid["row_heights"];
        data["column_widths"] = grid["column_widths"];
        var cells = new List<Obj>();
        var styles = new Dictionary<string, string>();
        var merges = new Dictionary<(int, int), int[]>();
        for (int i = 0; i < values.Length; i++)
        for (int j = 0; j < values[i].Length; j++)
        {
            int r = i + (int)grid["row"], k = j + (int)grid["column"];
            var cell = table.Cells[r, k];
            var info = formats[i][j];
            info["row"] = r;
            info["column"] = k;
            info["text"] = values[i][j];
            info["empty"] = cell.IsEmpty!;
            info["format_editable"] = cell.IsFormatEditable!;
            info["content_count"] = cell.Contents.Count;
            info["content_types"] = cell.ContentTypes.ToString();
            info["has_formula"] = cell.Contents.Count == 1 && cell.Contents[0].HasFormula;
            if (info.Get("text_style_handle") is string handle)
            {
                if (!styles.TryGetValue(handle, out var name))
                    styles[handle] = name = c.Read<TextStyleTableRecord>(cell.TextStyleId!.Value).Name;
                info["text_style"] = name;
            }
            if (info.Get("merge_range") is int[] m) merges.TryAdd((m[0], m[1]), m);
            cells.Add(info);
        }
        data["merges"] = merges.Values.ToArray();
        data["cells"] = cells;
        if (full)
        {
            data["etag"] = data.Digest();
            if (rows != nr || cols != nc)
                data["cells"] = cells.Where(x => (int)x["row"] >= firstRow && (int)x["row"] < firstRow + rows
                    && (int)x["column"] >= firstCol && (int)x["column"] < firstCol + cols).ToArray();
        }
        if (range.Count != 0)
            data["table_range"] = new Obj { ["row"] = firstRow, ["column"] = firstCol, ["rows"] = rows, ["columns"] = cols };
        return data;
    }
}

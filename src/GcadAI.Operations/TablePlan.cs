using Gssoft.Gscad.DatabaseServices;
using static GcadAI.Operations.DrawingContext;

namespace GcadAI.Operations;

// Prepare a detached expected grid without changing the database or constructing
// transient CAD entities. All coordinates refer to the original zero-based grid.
internal sealed class TablePlan
{
    internal readonly Obj Expected;
    internal readonly Obj Changes;
    internal readonly string? BeforeTag;
    internal readonly long Source;
    internal readonly string Method;
    private readonly List<Action<Table>> steps = [];
    private readonly List<Obj> cells;
    private readonly int rows, cols;
    private readonly ObjectId tableStyle;
    internal bool AddsTable => Method is "create_table" or "copy_table";

    internal TablePlan(DrawingContext c, string method, Obj p)
    {
        Method = method;
        string[] common = ["document_id", "space", "if_revision", "expected_insunits"];
        string[] fields = method switch
        {
            "create_table" => ["layer", "position", "table_style", "cells", "row_heights", "column_widths", "formats", "merges"],
            "copy_table" or "update_table" => ["handle", "etag", "position", "edits", "formats", "merges", "unmerges", "row_heights", "column_widths"],
            "trim_table" => ["handle", "etag", "columns"],
            _ => throw new Fault("METHOD_NOT_FOUND", "Unknown table method.")
        };
        p.Only([.. common, .. fields]);
        Changes = new Obj(p);
        foreach (var key in common.Concat(["handle", "etag"])) Changes.Remove(key);
        if (Changes.Count == 0) throw Fault.Invalid("No table changes requested.");

        if (method == "create_table")
        {
            var matrix = p.List("cells", 1, 1000);
            rows = matrix.Count;
            cols = (matrix[0] as List<object>)?.Count ?? 0;
            if (cols is < 1 or > 128 || rows * cols > 10000)
                throw Fault.Invalid("Expected a rectangular table of at most 10000 cells.");
            var styles = c.Read<DBDictionary>(c.Db.TableStyleDictionaryId);
            tableStyle = c.Db.Tablestyle;
            if (p.Has("table_style"))
            {
                string name = p.Str("table_style");
                if (name.Contains('|') || !styles.Contains(name))
                    throw new Fault("UNKNOWN_TABLE_STYLE", "Use an existing local table style.");
                tableStyle = styles.GetAt(name);
            }
            var layer = c.WritableLayer(p.Str("layer"));
            cells = [];
            Expected = new Obj
            {
                ["layer"] = layer.Name, ["table_style"] = styles.NameAt(tableStyle), ["table_style_handle"] = Hex(tableStyle.Handle),
                ["rows"] = rows, ["columns"] = cols, ["cells"] = cells
            };
            steps.Add(t =>
            {
                t.SetDatabaseDefaults(c.Db);
                t.LayerId = layer.ObjectId;
                t.TableStyle = tableStyle;
                t.SetSize(rows, cols);
                // A native table style may create a merged title automatically.
                if (cols > 1 && t.Cells[0, 0].IsMerged == true)
                    t.UnmergeCells(t.Cells[0, 0].GetMergeRange());
            });
            for (int i = 0; i < rows; i++)
            {
                if (matrix[i] is not List<object> row || row.Count != cols) throw Fault.Invalid("Ragged cells array.");
                for (int j = 0; j < cols; j++)
                {
                    string text = PlainText(row[j]);
                    cells.Add(new Obj { ["row"] = i, ["column"] = j, ["text"] = text, ["merged"] = false });
                    int r = i, k = j;
                    if (text.Length != 0) steps.Add(t => t.Cells[r, k].TextString = text);
                }
            }
        }
        else
        {
            Source = HandleValue(p.Str("handle"));
            var table = TableWorkflow.FindTable(c, Source);
            rows = table.Rows.Count;
            cols = table.Columns.Count;
            if (table.IsAProxy || !table.Visible || table.HasFields || table.BreakEnabled || (long)rows * cols > 10000)
                throw new Fault("PROTECTED_OBJECT", "Expected a visible, unsplit native table without fields, up to 10000 cells.");
            GuardAssociations(table);
            c.WritableLayer(table.Layer);
            tableStyle = table.TableStyle;
            Expected = TableWorkflow.Capture(c, table);
            BeforeTag = Expected.Str("etag");
            if (BeforeTag != p.Str("etag", null, 64)) throw new Fault("STALE_ENTITY", "Re-read the entire table before editing.");
            cells = (List<Obj>)Expected["cells"];
            foreach (var cell in cells)
                if (cell.Get("linked") is not false || (int)cell["content_count"] > 1 || cell.Bool("has_formula") ||
                    cell.Str("content_types") is not ("Unknown" or "Value"))
                    throw new Fault("PROTECTED_CELL", "Linked, formula, field, block and multi-content cells are protected.");
            // Overall extents are derived by CAD. All row and column sizes and
            // all unselected cell properties remain in the expected snapshot.
            foreach (string key in new[] { "etag", "width", "height", "merges" }) Expected.Remove(key);
            if (AddsTable) Expected.Remove("handle");
            if (method == "trim_table")
            {
                Trim(table, p);
                return;
            }
            if (p.Has("unmerges")) Ranges(p, false);
            if (p.Has("edits")) Edit(p);
        }

        if (AddsTable || p.Has("position"))
        {
            var position = Coordinates.Point(p.Get("position"), "position");
            if (method == "copy_table" && ((double[])Expected["position"]).SequenceEqual(Coordinates.XYZ(position)))
                throw Fault.Invalid("Specify a different position for the copy.");
            Expected["position"] = Coordinates.XYZ(position);
            steps.Add(t => t.Position = position);
        }
        if (p.Has("formats")) Format(c, p);
        if (p.Has("merges")) Ranges(p, true);
        if (method == "create_table" || p.Has("column_widths")) Dimensions(p, false);
        if (method == "create_table" || p.Has("row_heights")) Dimensions(p, true);
    }

    private static string PlainText(object value)
    {
        string text = Obj.StringValue(value, "cell text", 4096, true);
        if (text.Any(char.IsControl) || text.Contains("%<") || text.Contains(">%") || text.TrimStart().StartsWith('='))
            throw Fault.Invalid("Control characters, fields and formulas are not accepted.");
        return text;
    }

    private void Dimensions(Obj p, bool byRow)
    {
        string key = byRow ? "row_heights" : "column_widths";
        int count = byRow ? rows : cols;
        var sizes = p.List(key, count, count).Select(x => Obj.Number(x, key, 0.01, 1e7)).ToArray();
        var before = Expected.Get(key) as double[];
        Expected[key] = sizes;
        steps.Add(t =>
        {
            for (int i = 0; i < count; i++)
            {
                if (before != null && before[i] == sizes[i]) continue;
                if (byRow) t.Rows[i].Height = sizes[i];
                else t.Columns[i].Width = sizes[i];
            }
        });
    }

    private IEnumerable<(Obj patch, Obj cell, int row, int col)> Patches(Obj p, string key)
    {
        var seen = new HashSet<int>();
        foreach (var patch in p.Objects(key, 1, rows * cols))
        {
            int r = patch.Int("row", 0, rows - 1), k = patch.Int("column", 0, cols - 1);
            if (!seen.Add(r * cols + k)) throw Fault.Invalid($"Duplicate {key} at ({r},{k}).");
            var cell = cells[r * cols + k];
            if (cell.Get("merge_range") is int[] m && (m[0] != r || m[1] != k))
                throw new Fault("MERGE_CONFLICT", "Address the top-left cell or unmerge its exact range first.");
            yield return (patch, cell, r, k);
        }
    }

    private void Edit(Obj p)
    {
        foreach (var (patch, cell, r, k) in Patches(p, "edits"))
        {
            patch.Only("row", "column", "before", "after");
            string before = patch.Str("before", null, 4096, true), after = PlainText(patch.Get("after"));
            if ((string)cell["text"] != before) throw new Fault("STALE_CELL", $"Unexpected original text at ({r},{k}).");
            if (cell.Get("editable") is not true || cell.Get("data_type") is not "String" &&
                !(cell.Get("data_type") is "General" && before.Length == 0) || before.Contains("%<") || before.TrimStart().StartsWith('='))
                throw new Fault("PROTECTED_CELL", $"Only editable plain text or empty General cells can be filled at ({r},{k}).");
            if (before.StartsWith("{\\", StringComparison.Ordinal))
            {
                int split = before.LastIndexOf(';');
                if (split < 1 || !after.StartsWith(before[..(split + 1)], StringComparison.Ordinal) || !after.EndsWith('}'))
                    throw new Fault("FORMAT_GUARD", "Preserve the inline cell formatting prefix.");
            }
            if (after == before) continue;
            cell["text"] = after;
            if (cell.Get("data_type") is "General") cell["data_type"] = "String";
            cell.Remove("empty");
            cell.Remove("content_types");
            cell.Remove("content_count");
            steps.Add(t => t.Cells[r, k].TextString = after);
        }
    }

    private void Format(DrawingContext c, Obj p)
    {
        var textStyles = c.Read<TextStyleTable>(c.Db.TextStyleTableId);
        foreach (var (patch, cell, r, k) in Patches(p, "formats"))
        {
            patch.Only("row", "column", "style", "height", "alignment", "text_style");
            if (patch.Count <= 2) throw Fault.Invalid("Specify cell formatting.");
            if (cell.Has("format_editable") && cell.Get("format_editable") is not true)
                throw new Fault("PROTECTED_CELL", $"Formatting locked at ({r},{k}).");
            if (patch.Has("style"))
            {
                var style = patch.Str("style");
                if (!c.Read<TableStyle>(tableStyle).CellStyles.Contains(style))
                    throw new Fault("UNKNOWN_CELL_STYLE", "Use a cell style from this table style.");
                if (cell.Get("style") as string != style)
                {
                    // Named styles can supply new defaults. Only release the
                    // derived appearance of this explicitly restyled cell.
                    foreach (string field in new[] { "height", "alignment", "text_style", "text_style_handle",
                        "borders", "background_color", "content_color", "data_format", "data_type", "unit_type" })
                        cell.Remove(field);
                    cell["style"] = style;
                    steps.Add(t => t.Cells[r, k].Style = style);
                }
            }
            if (patch.Has("text_style"))
            {
                var name = patch.Str("text_style");
                if (!textStyles.Has(name)) throw new Fault("UNKNOWN_TEXT_STYLE", "Text style not found.");
                var record = c.Read<TextStyleTableRecord>(textStyles[name]);
                if (record.IsDependent || record.IsShapeFile) throw new Fault("PROTECTED_OBJECT", "Invalid local text style.");
                var id = record.ObjectId;
                cell["text_style"] = record.Name;
                cell["text_style_handle"] = Hex(record.Handle);
                steps.Add(t => t.Cells[r, k].TextStyleId = id);
            }
            if (patch.Has("height"))
            {
                double height = patch.Num("height", null, 0.01, 1e6);
                cell["height"] = height;
                steps.Add(t => t.Cells[r, k].TextHeight = height);
            }
            if (patch.Has("alignment"))
            {
                var name = patch.Str("alignment");
                if (!Enum.GetNames<CellAlignment>().Contains(name)) throw Fault.Invalid("Invalid cell alignment.");
                var alignment = Enum.Parse<CellAlignment>(name);
                cell["alignment"] = name;
                steps.Add(t => t.Cells[r, k].Alignment = alignment);
            }
        }
    }

    private void Ranges(Obj p, bool merge)
    {
        string key = merge ? "merges" : "unmerges";
        foreach (var item in p.List(key, 1, rows * cols / 2))
        {
            if (item is not List<object> { Count: 4 } values || values.Any(v => v is not long))
                throw Fault.Invalid("Expected [top,left,bottom,right] integer ranges.");
            int[] m = values.Select(v => (int)Obj.Number(v, key, 0, Math.Max(rows, cols) - 1)).ToArray();
            if (m[2] >= rows || m[3] >= cols || m[0] > m[2] || m[1] > m[3] || m[0] == m[2] && m[1] == m[3])
                throw Fault.Invalid("Expected a multi-cell rectangle inside the table.");
            for (int r = m[0]; r <= m[2]; r++)
            for (int k = m[1]; k <= m[3]; k++)
            {
                var cell = cells[r * cols + k];
                if (cell.Bool("merged") == merge || !merge &&
                    (cell.Get("merge_range") is not int[] prior || !m.SequenceEqual(prior)))
                    throw new Fault("MERGE_CONFLICT", "Overlapping or incomplete merged range.");
                if (merge && (cell.Get("editable") is false || cell.Get("format_editable") is false))
                    throw new Fault("PROTECTED_CELL", "Cannot merge protected cells.");
                if ((r != m[0] || k != m[1]) && ((string)cell["text"]).Length != 0)
                    throw new Fault("MERGE_CONFLICT", "The operation would hide nonempty cells.");
                cell["merged"] = merge;
                if (merge) cell["merge_range"] = m;
                else cell.Remove("merge_range");
            }
            steps.Add(t =>
            {
                var range = CellRange.Create(t, m[0], m[1], m[2], m[3]);
                if (merge) t.MergeCells(range);
                else t.UnmergeCells(range);
            });
        }
    }

    private void Trim(Table table, Obj p)
    {
        var columns = p.List("columns", 1, cols - 1);
        int keep = cols - columns.Count;
        for (int i = 0; i < columns.Count; i++)
            if (columns[i] is not long k || k != keep + i)
                throw Fault.Invalid("Only an explicit, ascending, contiguous set of trailing columns can be removed.");
        foreach (var cell in cells.Where(x => (int)x["column"] >= keep))
        {
            if (cell.Get("merged") is not false) throw new Fault("MERGE_CONFLICT", "A merged range intersects the requested columns.");
            if ((string)cell["text"] != "" || cell.Get("empty") is not true)
                throw new Fault("NONEMPTY_COLUMN", "A requested column contains data.");
            if (cell.Get("editable") is not true || cell.Get("format_editable") is not true)
                throw new Fault("PROTECTED_CELL", "Cannot remove locked cells.");
        }
        if (!CellRange.Create(table, 0, keep, rows - 1, cols - 1).CanDeleteColumns)
            throw new Fault("PROTECTED_CELL", "Native table disallows column deletion.");
        cells.RemoveAll(x => (int)x["column"] >= keep);
        Expected["columns"] = keep;
        Expected["column_widths"] = ((double[])Expected["column_widths"])[..keep];
        steps.Add(t => t.DeleteColumns(keep, columns.Count));
    }

    internal void Configure(Table target)
    {
        foreach (var step in steps) step(target);
    }
}

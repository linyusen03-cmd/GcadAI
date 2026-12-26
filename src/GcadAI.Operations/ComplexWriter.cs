// Adapted from AI-GCAD Bridge 0.8.0 for GcadAI 2026.
#nullable disable
using System;
using System.Collections.Generic;
using System.Linq;
using Gssoft.Gscad.DatabaseServices;
using Gssoft.Gscad.Geometry;
using static GcadAI.Operations.Coordinates;

namespace GcadAI.Operations
{
    internal static partial class Writer
    {
        private static void GuardBlock(DrawingContext c, BlockReference block)
        {
            BlockReader.GuardReference(c, block);
            GuardTree(c, c.Read<BlockTableRecord>(block.BlockTableRecord));
        }
        internal static void GuardTree(DrawingContext c, BlockTableRecord def, int depth = 0)
        {
            GuardDefinition(def);
            if (c.LocalDefinitions.Contains(def.ObjectId)) return;
            if (depth >= 8) throw new Fault("PROTECTED_BLOCK", "Deep or cyclic block tree.");
            foreach (ObjectId id in def)
            {
                if (++c.DefinitionMembers > 100000)
                    throw new Fault("SCAN_LIMIT", "Too many definition members to verify.");
                if (c.Tx.GetObject(id, OpenMode.ForRead) is BlockReference child)
                {
                    BlockReader.GuardReference(c, child);
                    GuardTree(c, c.Read<BlockTableRecord>(child.BlockTableRecord), depth + 1);
                }
            }
            c.LocalDefinitions.Add(def.ObjectId);
        }
        internal static void GuardDefinition(BlockTableRecord def)
        {
            if (def.IsAnonymous || def.IsLayout || def.IsFromExternalReference || def.IsFromOverlayReference ||
                def.IsDynamicBlock || def.IsDependent || def.IsUnloaded)
                throw new Fault("PROTECTED_BLOCK", "Only local static block definitions can be inserted or edited.");
        }
        private static void SetBlock(DrawingContext c, Mutation op, Obj s, BlockReference old)
        {
            var values = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            if (s.Has("attributes"))
            {
                var attrs = s.Map("attributes");
                if (attrs.Count < 1 || attrs.Count > 256)
                    throw Fault.Invalid("Provide 1..256 attribute values.");
                foreach (var pair in attrs)
                {
                    if (values.ContainsKey(pair.Key))
                        throw Fault.Invalid("Ambiguous tag: " + pair.Key);
                    values.Add(pair.Key, SafeText(pair.Value, "attributes", 2048, true));
                }
            }
            var all = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            if (old == null)
            {
                var bt = c.Read<BlockTable>(c.Db.BlockTableId);
                string name = s.Str("name");
                if (!bt.Has(name))
                    throw new Fault("UNKNOWN_BLOCK", "Block definition not found: " + name);
                var definition = c.Read<BlockTableRecord>(bt[name]);
                GuardTree(c, definition);
                var id = definition.ObjectId;
                var pos = Pt(s, "position");
                double angle = Angle(s, "rotation");
                var scale = s.Has("scale") ? s.List("scale", 3, 3).Select(x => Obj.Number(x, "scale", 1e-6, 1e6)).ToArray() : new[] { 1d, 1d, 1d };
                if (definition.BlockScaling == BlockScaling.Uniform && (scale[0] != scale[1] || scale[1] != scale[2]))
                    throw Fault.Invalid("This block requires uniform scale.");
                var defs = new List<ObjectId>();
                if (definition.HasAttributeDefinitions)
                {
                    foreach (ObjectId sub in definition)
                    {
                        if (!(c.Tx.GetObject(sub, OpenMode.ForRead) is AttributeDefinition def) || def.Constant)
                            continue;
                        if (def.IsMTextAttributeDefinition || def.HasFields || all.ContainsKey(def.Tag))
                            throw new Fault("PROTECTED_ATTRIBUTE", "Multiline, field-backed or duplicate tags are not supported.");
                        c.WritableLayer(def.Layer);
                        all[def.Tag] = values.TryGetValue(def.Tag, out string val) ? val : def.TextString;
                        defs.Add(sub);
                        if (defs.Count > 256)
                            throw Fault.Invalid("Too many attributes.");
                    }
                }
                op.Factory = _ => new BlockReference(pos, id);
                op.Configure = (_, e) => { var block = (BlockReference)e; block.ScaleFactors = new Scale3d(scale[0], scale[1], scale[2]); block.Rotation = angle; };
                op.AfterAppend = (ctx, e) =>
                {
                    var block = (BlockReference)e;
                    foreach (var defId in defs)
                    {
                        var def = ctx.Read<AttributeDefinition>(defId);
                        var attr = new AttributeReference();
                        bool registered = false;
                        try
                        {
                            attr.SetAttributeFromBlock(def, block.BlockTransform);
                            attr.TextString = all[def.Tag];
                            block.AttributeCollection.AppendAttribute(attr);
                            ctx.Tx.AddNewlyCreatedDBObject(attr, true);
                            registered = true;
                            if (!attr.IsDefaultAlignment)
                                attr.AdjustAlignment(ctx.Db);
                        }
                        finally { if (!registered) attr.Dispose(); }
                    }
                };
                op.Expected["position"] = XYZ(pos);
                op.Expected["name"] = definition.Name;
                op.Expected["rotation"] = angle;
                op.Expected["scale"] = scale;
            }
            else
            {
                if (values.Count == 0)
                    throw Fault.Invalid("Provide attributes to edit.");
                var toWrite = new List<ObjectId>();
                foreach (ObjectId id in old.AttributeCollection)
                {
                    var attr = c.Read<AttributeReference>(id);
                    if (all.ContainsKey(attr.Tag))
                        throw new Fault("PROTECTED_ATTRIBUTE", "Duplicate attribute tag.");
                    if (values.TryGetValue(attr.Tag, out string val))
                    {
                        if (attr.HasFields || attr.IsConstant || attr.IsMTextAttribute)
                            throw new Fault("PROTECTED_ATTRIBUTE", "Attribute is not plain editable text.");
                        c.WritableLayer(attr.Layer);
                        DrawingContext.GuardAssociations(attr);
                        toWrite.Add(id);
                        all.Add(attr.Tag, val);
                    }
                    else
                        all.Add(attr.Tag, attr.TextString);
                }
                op.Configure = (ctx, e) =>
                {
                    foreach (ObjectId id in toWrite)
                    {
                        var attr = (AttributeReference)ctx.Tx.GetObject(id, OpenMode.ForWrite);
                        attr.TextString = values[attr.Tag];
                        if (!attr.IsDefaultAlignment)
                            attr.AdjustAlignment(ctx.Db);
                        attr.DowngradeOpen();
                    }
                };
            }
            foreach (var key in values.Keys)
                if (!all.ContainsKey(key))
                    throw Fault.Invalid("Unknown or constant attribute tag: " + key);
            op.AttributeCount = all.Count;
            op.ExtraCheck = (ctx, e) =>
            {
                var block = (BlockReference)e;
                if (block.AttributeCollection.Count != all.Count)
                    throw new Fault("VERIFY_FAILED", "Attribute count changed.");
                var visited = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                foreach (ObjectId id in block.AttributeCollection)
                {
                    var attr = ctx.Read<AttributeReference>(id);
                    if (!visited.Add(attr.Tag) || !all.TryGetValue(attr.Tag, out string val) || attr.TextString != val)
                        throw new Fault("VERIFY_FAILED", "Attribute mismatch.");
                }
            };
        }

        private static string CellText(object value)
        {
            string s = SafeText(value, "cell text", 4096, true);
            if (s.TrimStart().StartsWith("=", StringComparison.Ordinal))
                throw Fault.Invalid("Cell formulas are not accepted.");
            return s;
        }

        private static void SetTable(DrawingContext c, Mutation op, Obj s, Table old)
        {
            Obj expected;
            if (old == null)
            {
                var pos = Pt(s, "position");
                double height = Size(s, "row_height"), width = Size(s, "column_width");
                var rows = s.List("cells", 1, 1000);
                int n = rows.Count, m = (rows[0] as List<object>)?.Count ?? 0;
                if (m < 1 || m > 128 || n * m > 10000)
                    throw Fault.Invalid("Expected a rectangular table of at most 10,000 cells.");
                op.CellCount = n * m;
                var contents = new string[n][];
                for (int i = 0; i < n; i++)
                {
                    if (!(rows[i] is List<object> row) || row.Count != m)
                        throw Fault.Invalid("Ragged cells array.");
                    contents[i] = row.Select(CellText).ToArray();
                }
                op.Factory = _ => new Table();
                op.Configure = (ctx, e) =>
                {
                    var t = (Table)e;
                    t.TableStyle = ctx.Db.Tablestyle;
                    t.SetSize(n, m);
                    t.Position = pos;
                    t.SetRowHeight(height);
                    t.SetColumnWidth(width);
                    if (m > 1 && t.Cells[0, 0].IsMerged == true)
                        t.UnmergeCells(CellRange.Create(t, 0, 0, 0, m - 1));
                    for (int i = 0; i < n; i++)
                        for (int j = 0; j < m; j++)
                            if (contents[i][j].Length != 0)
                                t.Cells[i, j].TextString = contents[i][j];
                    t.GenerateLayout();
                };
                // Layout is normalized on close. Force that calculation in the
                // transaction so minimum sizes cannot silently change after commit.
                op.AfterAppend = (_, e) =>
                {
                    ((Table)e).RecomputeTableBlock(true);
                    e.RecordGraphicsModified(true);
                };
                op.Expected["position"] = XYZ(pos);
                op.Expected["rows"] = n;
                op.Expected["columns"] = m;
                expected = new Obj
                {
                    ["values"] = contents,
                    ["row_heights"] = Enumerable.Repeat(height, n).ToArray(),
                    ["column_widths"] = Enumerable.Repeat(width, m).ToArray()
                };
            }
            else
            {
                expected = Snapshot.TableGrid(old, new Obj());
                var values = (string[][])expected["values"];
                var formatAfter = Snapshot.TableFormats(old, new Obj());
                var formats = (Obj[][])formatAfter["values"];
                var edits = new Dictionary<(int r, int k), string>();
                foreach (Obj patch in s.Objects("cells", 1, 10000))
                {
                    patch.Only("row", "column", "before", "after");
                    int r = patch.Int("row", 0, old.Rows.Count - 1), k = patch.Int("column", 0, old.Columns.Count - 1);
                    if (edits.ContainsKey((r, k)))
                        throw Fault.Invalid("Duplicate cell update.");
                    string before = patch.Str("before", null, 4096, true), next = CellText(patch.Get("after"));
                    if (values[r][k] != before)
                        throw new Fault("STALE_CELL", "Cell text differs from before.");
                    var cell = old.Cells[r, k];
                    var fmt = formats[r][k];
                    string type = fmt.Get("data_type") as string;
                    if (type != "String" && !(type == "General" && before.Length == 0))
                        throw new Fault("PROTECTED_CELL", "Only plain text or an empty General cell may be edited.");
                    if (cell.IsMerged == true || cell.IsLinked == true || cell.IsContentEditable != true || cell.Contents.Count > 1 ||
                        (cell.ContentTypes & (CellContentTypes.Field | CellContentTypes.Block)) != 0 ||
                        (cell.Contents.Count == 1 && cell.Contents[0].HasFormula))
                        throw new Fault("PROTECTED_CELL", "A linked, merged, locked, formula, field, block or multi-content cell cannot be replaced.");
                    if (before.Contains("%<") || before.TrimStart().StartsWith("=", StringComparison.Ordinal))
                        throw new Fault("PROTECTED_CELL", "Computed text cannot be replaced.");
                    if (before.StartsWith("{\\", StringComparison.Ordinal))
                    {
                        int split = before.LastIndexOf(';');
                        if (split < 1 || !next.StartsWith(before.Substring(0, split + 1), StringComparison.Ordinal) || !next.EndsWith("}", StringComparison.Ordinal))
                            throw new Fault("FORMAT_GUARD", "Preserve the cell's inline formatting prefix.");
                    }
                    edits[(r, k)] = next;
                    values[r][k] = next;
                    // GstarCAD 25.3.1 initializes an empty General cell as String
                    // when assigning TextString. No other type or format may drift.
                    if (type == "General" && next.Length > 0)
                        fmt["data_type"] = "String";
                }
                op.Expected["format_digest"] = formatAfter.Digest();
                op.Configure = (_, e) =>
                {
                    var t = (Table)e;
                    foreach (var x in edits)
                        t.Cells[x.Key.r, x.Key.k].TextString = x.Value;
                    t.RecomputeTableBlock(true);
                };
                op.Expected["rows"] = old.Rows.Count;
                op.Expected["columns"] = old.Columns.Count;
                op.Expected["position"] = XYZ(old.Position);
                op.Expected["table_style"] = old.TableStyleName;
            }
            op.ExtraCheck = (_, e) =>
            {
                var table = (Table)e;
                string diff = Verification.Difference(expected, Snapshot.TableGrid(table, new Obj()), 1e-7);
                if (diff != null)
                    throw new Fault("VERIFY_FAILED", "Table mismatch: " + diff);
                for (int i = 0; i < table.Rows.Count; i++)
                    if (table.Rows[i].Height + 1e-7 < table.Rows[i].MinimumHeight)
                        throw new Fault("VERIFY_FAILED", "Table row below minimum height at index " + i);
                for (int i = 0; i < table.Columns.Count; i++)
                    if (table.Columns[i].Width + 1e-7 < table.Columns[i].MinimumWidth)
                        throw new Fault("VERIFY_FAILED", "Table column below minimum width at index " + i);
            };
        }
    }
}

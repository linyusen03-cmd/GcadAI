// Adapted from AI-GCAD Bridge 0.8.0 for GcadAI 2026.
#nullable disable
using System;
using System.Collections.Generic;
using System.Linq;
using Gssoft.Gscad.DatabaseServices;
using Gssoft.Gscad.Geometry;
using static GcadAI.Operations.Coordinates;
using static GcadAI.Operations.DrawingContext;

namespace GcadAI.Operations
{
    // Return plain values only. No live CAD objects escape the transaction.
    internal static class Snapshot
    {
        public static string Kind(Entity e)
        {
            if (e.GetType() == typeof(DBText))
                return "Text";
            if (e.GetType() == typeof(DBPoint))
                return "Point";
            return e.GetType().Name;
        }
        public static bool IsType(Entity e, HashSet<string> types)
        {
            if (types == null || types.Contains(Kind(e)))
                return true;
            var cls = e.GetRXClass();
            return types.Contains(cls.Name) || types.Contains(cls.DxfName) || types.Contains(e.GetType().Name);
        }
        public static double[][] Bounds(Entity e)
        {
            try
            {
                Extents3d ex = e.GeometricExtents;
                return new[] { XYZ(ex.MinPoint), XYZ(ex.MaxPoint) };
            }
            catch (Gssoft.Gscad.Runtime.Exception) { return null; }
        }
        public static string EffectiveName(DrawingContext c, BlockReference b)
        {
            if (b.IsDynamicBlock && !b.DynamicBlockTableRecord.IsNull)
                return c.Read<BlockTableRecord>(b.DynamicBlockTableRecord).Name;
            return b.Name;
        }
        public static string Text(Entity entity)
        {
            if (entity is DBText t)
                return t.TextString;
            if (entity is MText m)
                return m.Text;
            if (entity is Dimension d)
                return d.DimensionText;
            return null;
        }
        public static Obj EntityData(DrawingContext c, Entity e, bool etag = true)
        {
            var cls = e.GetRXClass();
            var map = new Obj
            {
                ["handle"] = Hex(e.Handle),
                ["type"] = Kind(e),
                ["class"] = cls.Name,
                ["dxf"] = cls.DxfName,
                ["layer"] = e.Layer,
                ["color_index"] = e.ColorIndex,
                ["visible"] = e.Visible,
                ["linetype"] = e.Linetype,
                ["linetype_scale"] = e.LinetypeScale,
                ["lineweight"] = (int)e.LineWeight
            };
            var color = e.Color;
            if (color.IsByColor)
                map["rgb"] = new int[] { color.Red, color.Green, color.Blue };
            switch (e)
            {
                case Line l:
                    map["start"] = XYZ(l.StartPoint);
                    map["end"] = XYZ(l.EndPoint);
                    map["length"] = l.Length;
                    map["normal"] = XYZ(l.Normal);
                    map["thickness"] = l.Thickness;
                    break;
                case Circle circle:
                    map["center"] = XYZ(circle.Center);
                    map["radius"] = circle.Radius;
                    map["normal"] = XYZ(circle.Normal);
                    map["thickness"] = circle.Thickness;
                    map["closed"] = true;
                    map["area"] = Math.PI * circle.Radius * circle.Radius;
                    map["length"] = 2 * Math.PI * circle.Radius;
                    break;
                case Arc a:
                    map["center"] = XYZ(a.Center);
                    map["radius"] = a.Radius;
                    map["start_angle"] = a.StartAngle;
                    map["end_angle"] = a.EndAngle;
                    map["length"] = a.Length;
                    map["start"] = XYZ(a.StartPoint);
                    map["end"] = XYZ(a.EndPoint);
                    map["normal"] = XYZ(a.Normal);
                    break;
                case DBPoint point:
                    map["position"] = XYZ(point.Position);
                    map["normal"] = XYZ(point.Normal);
                    break;
                case Polyline p:
                    ReadPolyline(map, p);
                    break;
                case Polyline2d p2:
                    var v2 = new List<double[]>();
                    var bulge = new List<double>();
                    foreach (ObjectId id in p2)
                    {
                        if (v2.Count >= 100000)
                            throw Limit();
                        var v = c.Read<Vertex2d>(id);
                        v2.Add(XYZ(p2.VertexPosition(v)));
                        bulge.Add(v.Bulge);
                    }
                    map["vertices"] = v2;
                    map["bulges"] = bulge;
                    map["closed"] = p2.Closed;
                    break;
                case Polyline3d p3:
                    var v3 = new List<double[]>();
                    foreach (ObjectId id in p3)
                    {
                        if (v3.Count >= 100000)
                            throw Limit();
                        v3.Add(XYZ(c.Read<PolylineVertex3d>(id).Position));
                    }
                    map["vertices"] = v3;
                    map["closed"] = p3.Closed;
                    break;
                case DBText t:
                    map["text"] = t.TextString;
                    map["position"] = XYZ(t.Position);
                    map["height"] = t.Height;
                    map["rotation"] = t.Rotation;
                    map["width_factor"] = t.WidthFactor;
                    map["text_style"] = t.TextStyleName;
                    map["normal"] = XYZ(t.Normal);
                    map["alignment"] = t.Justify.ToString();
                    if (!t.IsDefaultAlignment)
                        map["alignment_point"] = XYZ(t.AlignmentPoint);
                    if (t is AttributeDefinition ad)
                    {
                        map["tag"] = ad.Tag;
                        map["constant"] = ad.Constant;
                        map["invisible"] = ad.Invisible;
                        map["prompt"] = ad.Prompt;
                    }
                    break;
                case MText m:
                    map["contents"] = m.Contents;
                    map["text"] = m.Text;
                    map["position"] = XYZ(m.Location);
                    map["height"] = m.TextHeight;
                    map["width"] = m.Width;
                    map["rotation"] = m.Rotation;
                    map["normal"] = XYZ(m.Normal);
                    map["text_style"] = m.TextStyleName;
                    map["alignment"] = m.Attachment.ToString();
                    break;
                case Table table:
                    map["position"] = XYZ(table.Position);
                    map["rotation"] = table.Rotation;
                    map["rows"] = table.Rows.Count;
                    map["columns"] = table.Columns.Count;
                    map["table_style"] = table.TableStyleName;
                    if (etag && (long)table.Rows.Count * table.Columns.Count <= 10000 && table.Rows.Count > 0 && table.Columns.Count > 0)
                    {
                        map["table_digest"] = TableGrid(table, new Obj()).Digest();
                        map["format_digest"] = TableFormats(table, new Obj()).Digest();
                    }
                    map["width"] = table.Width;
                    map["height"] = table.Height;
                    break;
                case BlockReference block:
                    map["position"] = XYZ(block.Position);
                    map["rotation"] = block.Rotation;
                    var factors = block.ScaleFactors;
                    map["scale"] = new[] { factors.X, factors.Y, factors.Z };
                    map["name"] = EffectiveName(c, block);
                    map["definition"] = block.Name;
                    map["dynamic"] = block.IsDynamicBlock;
                    map["normal"] = XYZ(block.Normal);
                    map["transform"] = block.BlockTransform.ToArray();
                    var attrs = new List<Obj>();
                    foreach (ObjectId id in block.AttributeCollection)
                    {
                        if (attrs.Count >= 4096)
                            throw Limit();
                        var att = c.Read<AttributeReference>(id);
                        attrs.Add(new Obj
                        {
                            ["tag"] = att.Tag,
                            ["text"] = att.TextString,
                            ["handle"] = Hex(att.Handle),
                            ["position"] = XYZ(att.Position),
                            ["layer"] = att.Layer,
                            ["text_style"] = att.TextStyleName,
                            ["height"] = att.Height,
                            ["alignment"] = att.Justify.ToString(),
                            ["alignment_point"] = att.IsDefaultAlignment ? null : XYZ(att.AlignmentPoint),
                            ["invisible"] = att.Invisible,
                            ["multiline"] = att.IsMTextAttribute
                        });
                    }
                    map["attributes"] = attrs;
                    break;
                case Ellipse ell:
                    map["center"] = XYZ(ell.Center);
                    map["major_axis"] = XYZ(ell.MajorAxis);
                    map["minor_axis"] = XYZ(ell.MinorAxis);
                    map["closed"] = ell.Closed;
                    map["start_angle"] = ell.StartAngle;
                    map["end_angle"] = ell.EndAngle;
                    break;
                case Solid solid:
                    // Native SOLID stores the final two vertices in strip order.
                    var third = solid.GetPointAt(3);
                    var fourth = solid.GetPointAt(2);
                    var outline = new List<double[]> { XYZ(solid.GetPointAt(0)), XYZ(solid.GetPointAt(1)), XYZ(third) };
                    if (!third.Equals(fourth)) outline.Add(XYZ(fourth));
                    map["vertices"] = outline.ToArray();
                    map["normal"] = XYZ(solid.Normal);
                    map["thickness"] = solid.Thickness;
                    break;
                case Leader leader:
                    map["arrow"] = leader.HasArrowHead;
                    map["dim_style"] = leader.DimensionStyleName;
                    map["dim_scale"] = leader.Dimscale;
                    map["vertices"] = Enumerable.Range(0, leader.NumVertices).Select(i => XYZ(leader.VertexAt(i))).ToArray();
                    break;
                case MLeader ml:
                    map["leader_lines"] = ml.LeaderLineCount;
                    map["branches"] = AnnotationGeometry.ReadBranches(ml);
                    if (ml.LeaderLineCount == 1)
                    {
                        int index = (int)ml.GetLeaderLineIndexes((int)ml.GetLeaderIndexes()[0])[0];
                        map["vertices"] = Enumerable.Range(0, ml.VerticesCount(index)).Select(i => XYZ(ml.GetVertex(index, i))).ToArray();
                    }
                    if (ml.ContentType == ContentType.MTextContent)
                    {
                        using (var text = ml.MText)
                            map["text"] = text?.Contents;
                        map["height"] = ml.TextHeight;
                        map["text_position"] = XYZ(ml.TextLocation);
                    }
                    break;
                case Dimension dim:
                    map["dim_style"] = dim.DimensionStyleName;
                    map["dim_scale"] = dim.Dimscale;
                    map["dim_lfac"] = dim.Dimlfac;
                    if (dim is RadialDimension radial)
                    {
                        map["center"] = XYZ(radial.Center);
                        map["chord"] = XYZ(radial.ChordPoint);
                    }
                    else if (dim is DiametricDimension dia)
                    {
                        map["chord"] = XYZ(dia.ChordPoint);
                        map["far_chord"] = XYZ(dia.FarChordPoint);
                    }
                    else if (dim is OrdinateDimension ord)
                    {
                        map["position"] = XYZ(ord.DefiningPoint);
                        map["leader_end"] = XYZ(ord.LeaderEndPoint);
                        map["axis"] = ord.UsingXAxis ? "X" : "Y";
                        map["origin"] = XYZ(ord.Origin);
                    }
                    else if (dim is ArcDimension arcDim)
                    {
                        map["center"] = XYZ(arcDim.CenterPoint);
                        map["start"] = XYZ(arcDim.XLine1Point);
                        map["end"] = XYZ(arcDim.XLine2Point);
                        map["arc_point"] = XYZ(arcDim.ArcPoint);
                    }
                    else if (dim is Point3AngularDimension ang)
                    {
                        map["center"] = XYZ(ang.CenterPoint);
                        map["start"] = XYZ(ang.XLine1Point);
                        map["end"] = XYZ(ang.XLine2Point);
                        map["arc_point"] = XYZ(ang.ArcPoint);
                    }
                    else if (dim is LineAngularDimension2 lineAng)
                    {
                        map["start"] = XYZ(lineAng.XLine1Start);
                        map["end"] = XYZ(lineAng.XLine1End);
                        map["second_start"] = XYZ(lineAng.XLine2Start);
                        map["second_end"] = XYZ(lineAng.XLine2End);
                        map["arc_point"] = XYZ(lineAng.ArcPoint);
                    }
                    map["text"] = dim.DimensionText;
                    map["text_position"] = XYZ(dim.TextPosition);
                    try
                    {
                        map["measurement"] = dim.Measurement;
                    }
                    catch (Gssoft.Gscad.Runtime.Exception) { map["measurement"] = null; }
                    if (dim is RotatedDimension rd)
                    {
                        map["start"] = XYZ(rd.XLine1Point);
                        map["end"] = XYZ(rd.XLine2Point);
                        map["dim_line_point"] = XYZ(rd.DimLinePoint);
                        map["rotation"] = rd.Rotation;
                    }
                    else if (dim is AlignedDimension al)
                    {
                        map["start"] = XYZ(al.XLine1Point);
                        map["end"] = XYZ(al.XLine2Point);
                        map["dim_line_point"] = XYZ(al.DimLinePoint);
                    }
                    break;
                case Hatch h:
                    map["pattern"] = h.PatternName;
                    map["loops"] = h.NumberOfLoops;
                    map["pattern_scale"] = h.PatternScale;
                    map["pattern_angle"] = h.PatternAngle;
                    map["associative"] = h.Associative;
                    try
                    {
                        map["area"] = h.Area;
                    }
                    catch (Gssoft.Gscad.Runtime.Exception) { map["area"] = null; }
                    break;
            }
            if (etag)
                map["etag"] = map.Digest();
            return map;
        }
        private static Fault Limit() => new Fault("OBJECT_TOO_LARGE", "Request just handle, layer and type for this object.");
        private static void ReadPolyline(Obj map, Polyline p)
        {
            int n = p.NumberOfVertices;
            if (n > 100000)
                throw Limit();
            var points = new double[n][];
            var bulges = new double[n];
            var widths = new double[n][];
            for (int i = 0; i < n; i++)
            {
                points[i] = XYZ(p.GetPoint3dAt(i));
                bulges[i] = p.GetBulgeAt(i);
                widths[i] = new[] { p.GetStartWidthAt(i), p.GetEndWidthAt(i) };
            }
            map["vertices"] = points;
            map["bulges"] = bulges;
            map["widths"] = widths;
            map["closed"] = p.Closed;
            map["elevation"] = p.Elevation;
            map["normal"] = XYZ(p.Normal);
            map["thickness"] = p.Thickness;
            if (n >= 2)
                map["length"] = p.Length;
            if (n >= 2 && p.Closed)
            {
                try
                {
                    map["area"] = p.Area;
                }
                catch (Gssoft.Gscad.Runtime.Exception) { map["area"] = null; }
            }
        }
        private static (int row, int column, int rows, int columns) Window(Table table, Obj range)
        {
            range.Only("row", "column", "rows", "columns");
            int nr = table.Rows.Count, nc = table.Columns.Count;
            int r = range.Int("row", 0, nr - 1, 0), k = range.Int("column", 0, nc - 1, 0);
            int rows = range.Int("rows", 1, nr - r, nr - r), cols = range.Int("columns", 1, nc - k, nc - k);
            if ((long)rows * cols > 10000)
                throw Fault.Invalid("Request up to 10,000 cells at once using table_range.");
            return (r, k, rows, cols);
        }
        public static Obj TableFormats(Table table, Obj range, bool appearance = false)
        {
            var (r, k, rows, cols) = Window(table, range);
            var values = new Obj[rows][];
            for (int i = 0; i < rows; i++)
            {
                values[i] = new Obj[cols];
                for (int j = 0; j < cols; j++)
                {
                    var cell = table.Cells[r + i, k + j];
                    var style = cell.TextStyleId;
                    var data = cell.DataType;
                    var fmt = new Obj
                    {
                        ["style"] = cell.Style,
                        ["alignment"] = cell.Alignment?.ToString(),
                        ["height"] = cell.TextHeight,
                        ["text_style_handle"] = style.HasValue && !style.Value.IsNull ? Hex(style.Value.Handle) : null,
                        ["merged"] = cell.IsMerged,
                        ["linked"] = cell.IsLinked,
                        ["editable"] = cell.IsContentEditable,
                        ["data_format"] = cell.DataFormat,
                        ["data_type"] = data?.DataType.ToString(),
                        ["unit_type"] = data?.UnitType.ToString()
                    };
                    if (appearance)
                    {
                        fmt["content_color"] = cell.ContentColor?.ColorIndex;
                        fmt["background_color"] = cell.BackgroundColor?.ColorIndex;
                        if ((cell.ContentTypes & CellContentTypes.Block) != 0 && !cell.BlockTableRecordId.IsNull)
                            fmt["block_handle"] = Hex(cell.BlockTableRecordId.Handle);
                        var borders = cell.Borders;
                        Obj Edge(CellBorder edge, GridLineType type)
                        {
                            // Right.Color in 25.3.1 is inconsistent. Read the native grid by edge type.
#pragma warning disable CS0618
                            var color = table.GetGridColor(r + i, k + j, type);
#pragma warning restore CS0618
                            return new Obj { ["color"] = color?.ColorIndex, ["weight"] = (int?)edge.LineWeight, ["visible"] = edge.IsVisible };
                        }
                        fmt["borders"] = new Obj
                        {
                            ["left"] = Edge(borders.Left, GridLineType.VerticalLeft),
                            ["right"] = Edge(borders.Right, GridLineType.VerticalRight),
                            ["top"] = Edge(borders.Top, GridLineType.HorizontalTop),
                            ["bottom"] = Edge(borders.Bottom, GridLineType.HorizontalBottom)
                        };
                    }
                    if (cell.IsMerged == true)
                    {
                        var merged = cell.GetMergeRange();
                        fmt["merge_range"] = new[] { merged.TopRow, merged.LeftColumn, merged.BottomRow, merged.RightColumn };
                    }
                    values[i][j] = fmt;
                }
            }
            return new Obj { ["row"] = r, ["column"] = k, ["values"] = values };
        }
        public static Obj TableGrid(Table table, Obj range)
        {
            var (r, k, rows, cols) = Window(table, range);
            var values = new string[rows][];
            var heights = new double[rows];
            var widths = new double[cols];
            int chars = 0;
            for (int j = 0; j < cols; j++)
                widths[j] = table.Columns[k + j].Width;
            for (int i = 0; i < rows; i++)
            {
                heights[i] = table.Rows[r + i].Height;
                values[i] = new string[cols];
                for (int j = 0; j < cols; j++)
                {
                    string cell = table.Cells[r + i, k + j].TextString ?? "";
                    if ((chars += cell.Length) > 1000000)
                        throw Limit();
                    values[i][j] = cell;
                }
            }
            return new Obj { ["row"] = r, ["column"] = k, ["values"] = values, ["row_heights"] = heights, ["column_widths"] = widths };
        }
    }
}

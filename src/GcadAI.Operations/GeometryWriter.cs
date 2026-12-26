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
        private static void SetPolyline(Mutation op, Obj s, Polyline old)
        {
            if (old != null && !old.Normal.IsEqualTo(Vector3d.ZAxis))
                throw new Fault("UNSUPPORTED_PLANE", "Vertex editing requires a WCS +Z polyline.");
            var rows = s.Has("vertices") || old == null ? s.List("vertices", 2, 50000) : null;
            int n = rows?.Count ?? old.NumberOfVertices;
            op.VertexCount = n;
            if (old != null && old.NumberOfVertices != n)
                throw Fault.Invalid("Updates must preserve vertex count.");
            if (n < 2 || n > 50000)
                throw Fault.Invalid("Expected 2..50000 vertices.");
            bool closed = s.Bool("closed", old?.Closed ?? false);
            var points = new Point2d[n];
            var xyz = new double[n][];
            var bulges = new double[n];
            var widths = new double[n][];
            var bs = s.Has("bulges") ? s.List("bulges", n, n) : null;
            var ws = s.Has("widths") ? s.List("widths", n, n) : null;
            if (ws != null && s.Has("constant_width"))
                throw Fault.Invalid("Choose widths or constant_width.");
            double width = s.Num("constant_width", 0, 0, 1e9);
            double z = old?.Elevation ?? s.Num("elevation", 0);
            if (rows != null && old == null && !s.Has("elevation") && rows[0] is List<object> first && first.Count == 3)
                z = Obj.Number(first[2], "vertices.z");
            for (int i = 0; i < n; i++)
            {
                Point3d p = rows != null ? Point(rows[i], "vertices", old != null || s.Has("elevation") ? z : null) : old.GetPoint3dAt(i);
                if (rows != null && ((List<object>)rows[i]).Count == 3 && Math.Abs(z - p.Z) > 1e-8)
                    throw Fault.Invalid("All polyline vertices must share the same elevation.");
                points[i] = new Point2d(p.X, p.Y);
                if (i > 0 && points[i].GetDistanceTo(points[i - 1]) < MinLength)
                    throw Fault.Invalid("Consecutive vertices are coincident.");
                xyz[i] = new[] { p.X, p.Y, z };
                bulges[i] = bs == null ? (old?.GetBulgeAt(i) ?? 0) : Obj.Number(bs[i], "bulges", -1e5, 1e5);
                if (ws != null)
                {
                    if (!(ws[i] is List<object> pair) || pair.Count != 2)
                        throw Fault.Invalid("Each width is a [start,end] pair.");
                    widths[i] = new[] { Obj.Number(pair[0], "widths", 0, 1e9), Obj.Number(pair[1], "widths", 0, 1e9) };
                }
                else if (old != null && !s.Has("constant_width"))
                    widths[i] = new[] { old.GetStartWidthAt(i), old.GetEndWidthAt(i) };
                else
                    widths[i] = new[] { width, width };
            }
            if (closed && points[0].GetDistanceTo(points[n - 1]) < MinLength)
                throw Fault.Invalid("Do not repeat the first vertex on a closed polyline.");
            if (closed && n == 2 && Math.Abs(bulges[0] + bulges[1]) < 1e-10)
                throw Fault.Invalid("A closed two-point polyline requires an arc.");
            if (old == null)
                op.Factory = _ => new Polyline(n);
            bool creating = old == null;
            op.Configure = (_, e) =>
            {
                var pl = (Polyline)e;
                if (creating)
                    pl.Elevation = z;
                for (int i = 0; i < n; i++)
                {
                    if (creating)
                        pl.AddVertexAt(i, points[i], bulges[i], widths[i][0], widths[i][1]);
                    else
                    {
                        if (rows != null)
                            pl.SetPointAt(i, points[i]);
                        if (bs != null)
                            pl.SetBulgeAt(i, bulges[i]);
                        if (ws != null || s.Has("constant_width"))
                        {
                            pl.SetStartWidthAt(i, widths[i][0]);
                            pl.SetEndWidthAt(i, widths[i][1]);
                        }
                    }
                }
                if (creating || s.Has("closed"))
                    pl.Closed = closed;
            };
            op.Expected["vertices"] = xyz;
            op.Expected["closed"] = closed;
            op.Expected["bulges"] = bulges;
            op.Expected["widths"] = widths;
            op.Expected["elevation"] = z;
        }

        private static void SetText(Mutation op, Obj s, Entity old)
        {
            bool create = old == null;
            bool single = op.Kind == "Text";
            bool pos = create || s.Has("position"), ht = create || s.Has("height"), rot = create || s.Has("rotation");
            var pt = pos ? Pt(s, "position") : Point3d.Origin;
            double height = ht ? Size(s, "height") : 0, angle = Angle(s, "rotation");
            if (pos)
                op.Expected["position"] = XYZ(pt);
            if (ht)
                op.Expected["height"] = height;
            if (rot)
                op.Expected["rotation"] = angle;
            AttachmentPoint? justify = null;
            if (s.Has("alignment"))
            {
                string name = s.Str("alignment");
                if (!new[] { "TopLeft", "TopCenter", "TopRight", "MiddleLeft", "MiddleCenter", "MiddleRight", "BottomLeft", "BottomCenter", "BottomRight" }.Contains(name))
                    throw Fault.Invalid("Use Top/Middle/Bottom with Left/Center/Right.");
                justify = (AttachmentPoint)Enum.Parse(typeof(AttachmentPoint), name);
                op.Expected["alignment"] = name;
                if (single)
                {
                    if (!pos)
                        throw Fault.Invalid("Single-line justification requires position.");
                    op.Expected.Remove("position");
                    op.Expected["alignment_point"] = XYZ(pt);
                }
            }
            if (single)
            {
                if (!justify.HasValue && old is DBText ot && !ot.IsDefaultAlignment && (pos || ht || s.Has("width_factor") || rot))
                    throw new Fault("NONDEFAULT_ALIGNMENT", "Use delta to move a justified text. Change its text separately.");
                string value = create || s.Has("text") ? SafeText(s.Get("text"), "text", 2048) : null;
                double factor = s.Num("width_factor", 1, 0.01, 100);
                if (create)
                    op.Factory = _ => new DBText();
                op.Configure = (ctx, e) =>
                {
                    var t = (DBText)e;
                    if (pos)
                        t.Position = pt;
                    if (ht)
                        t.Height = height;
                    if (rot)
                        t.Rotation = angle;
                    if (value != null)
                        t.TextString = value;
                    if (create || s.Has("width_factor"))
                        t.WidthFactor = factor;
                    if (justify.HasValue)
                    {
                        t.Justify = justify.Value;
                        t.AlignmentPoint = pt;
                    }
                    if (!create && !t.IsDefaultAlignment)
                        t.AdjustAlignment(ctx.Db);
                };
                if (create && justify.HasValue)
                    op.AfterAppend = (ctx, e) => ((DBText)e).AdjustAlignment(ctx.Db);
                if (value != null)
                    op.Expected["text"] = value;
                if (create || s.Has("width_factor"))
                    op.Expected["width_factor"] = factor;
            }
            else
            {
                string value = create || s.Has("contents") ? SafeText(s.Get("contents"), "contents", 30000) : null;
                double width = s.Num("width", 0, 0, 1e10);
                if (create)
                    op.Factory = _ => new MText();
                op.Configure = (_, e) =>
                {
                    var m = (MText)e;
                    if (justify.HasValue)
                        m.Attachment = justify.Value;
                    if (pos)
                        m.Location = pt;
                    if (ht)
                        m.TextHeight = height;
                    if (rot)
                        m.Rotation = angle;
                    if (create || s.Has("width"))
                        m.Width = width;
                    if (value != null)
                        m.Contents = value;
                };
                if (value != null)
                    op.Expected["contents"] = value;
                if (create || s.Has("width"))
                    op.Expected["width"] = width;
            }
        }
        private static void SetDimension(Mutation op, Obj s, Dimension old)
        {
            string text = s.Has("text") ? SafeText(s["text"], "text", 1024, true) : "";
            if (text.Length != 0 && !text.Contains("<>", StringComparison.Ordinal))
                throw Fault.Invalid("Use an automatic measurement. Literal dimension overrides are disabled.");
            bool geometry = s.Has("start") || s.Has("end") || s.Has("dim_line_point") || s.Has("rotation");
            if (old == null || geometry)
            {
                if (!s.Has("start") || !s.Has("end") || !s.Has("dim_line_point"))
                    throw Fault.Invalid("Supply both extension points and the dimension-line point.");
                if (old != null && (!old.Normal.IsEqualTo(Vector3d.ZAxis) || Math.Abs(old.Dimlfac - 1) > 1e-12
                    || !string.IsNullOrEmpty(old.DimensionText) && !old.DimensionText.Contains("<>", StringComparison.Ordinal)))
                    throw Fault.Invalid("Expected a WCS +Z dimension with the original automatic measurement.");
                Point3d a = Pt(s, "start"), b = Pt(s, "end"), dim = Pt(s, "dim_line_point");
                RequireDistinct(a, b, "Dimension extension points");
                if (Math.Abs(a.Z - b.Z) > 1e-8 || Math.Abs(dim.Z - a.Z) > 1e-8)
                    throw Fault.Invalid("Dimension points must be coplanar in XY.");
                op.Expected["start"] = XYZ(a);
                op.Expected["end"] = XYZ(b);
                bool rotated = op.Kind == "RotatedDimension";
                double angle = rotated ? Angle(s, "rotation", old is RotatedDimension current ? current.Rotation : 0)
                    : Math.Atan2(b.Y - a.Y, b.X - a.X);
                double span = rotated ? Math.Abs((b.X - a.X) * Math.Cos(angle) + (b.Y - a.Y) * Math.Sin(angle))
                    : a.DistanceTo(b);
                if (span < MinLength) throw Fault.Invalid("A dimension cannot measure a zero projection.");
                op.Expected["measurement"] = span;
                if (rotated) op.Expected["rotation"] = angle;
                if (old == null)
                {
                    op.Factory = c => rotated ? new RotatedDimension(angle, a, b, dim, text, c.Db.Dimstyle)
                        : new AlignedDimension(a, b, dim, text, c.Db.Dimstyle);
                }
                else
                {
                    op.Configure += (_, e) =>
                    {
                        if (e is RotatedDimension rd)
                        {
                            rd.XLine1Point = a;
                            rd.XLine2Point = b;
                            rd.Rotation = angle;
                            rd.DimLinePoint = dim;
                        }
                        else
                        {
                            var ad = (AlignedDimension)e;
                            ad.XLine1Point = a;
                            ad.XLine2Point = b;
                            ad.DimLinePoint = dim;
                        }
                    };
                }
                op.ExtraCheck += (_, e) =>
                {
                    Point3d point = e is RotatedDimension rd ? rd.DimLinePoint : ((AlignedDimension)e).DimLinePoint;
                    double offset = (point.Y - dim.Y) * Math.Cos(angle) - (point.X - dim.X) * Math.Sin(angle);
                    if (Math.Abs(offset) > 1e-6 || Math.Abs(point.Z - dim.Z) > 1e-6 ||
                        Math.Abs(((Dimension)e).Dimlfac - 1) > 1e-12)
                        throw new Fault("VERIFY_FAILED", "Dimension line or measurement scale differs.");
                };
            }
            if (old != null && s.Has("text"))
                op.Configure += (_, e) => ((Dimension)e).DimensionText = text;
            if (s.Has("text"))
                op.Expected["text"] = text;
        }
    }
}

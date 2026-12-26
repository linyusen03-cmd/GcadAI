// Adapted from AI-GCAD Bridge 0.8.0 for GcadAI 2026.
#nullable disable
using System;
using System.Linq;
using Gssoft.Gscad.DatabaseServices;
using Gssoft.Gscad.Geometry;
using static GcadAI.Operations.DrawingContext;

namespace GcadAI.Operations
{
    internal static partial class Writer
    {
        private static void PrepareStyle(DrawingContext c, Mutation op, Obj s)
        {
            if (s.Has("lineweight"))
            {
                var weight = (LineWeight)s.Int("lineweight", -3, 211);
                if (!Enum.IsDefined(typeof(LineWeight), weight))
                    throw Fault.Invalid("Unsupported CAD lineweight. Use a standard value in 0.01 mm.");
                op.Weight = weight;
                op.Expected["lineweight"] = (int)weight;
            }
            if (s.Has("linetype_scale"))
            {
                op.LineScale = Size(s, "linetype_scale");
                op.Expected["linetype_scale"] = op.LineScale.Value;
            }
            if (s.Has("linetype"))
            {
                var table = c.Read<LinetypeTable>(c.Db.LinetypeTableId);
                string name = s.Str("linetype");
                if (!table.Has(name))
                    throw new Fault("UNKNOWN_LINETYPE", "The linetype must already be loaded.");
                var record = c.Read<LinetypeTableRecord>(table[name]);
                if (record.IsDependent)
                    throw new Fault("PROTECTED_OBJECT", "Externally dependent linetype.");
                op.LineType = record.ObjectId;
                op.Expected["linetype"] = record.Name;
            }
            if (s.Has("text_style"))
            {
                var table = c.Read<TextStyleTable>(c.Db.TextStyleTableId);
                string name = s.Str("text_style");
                if (!table.Has(name))
                    throw new Fault("UNKNOWN_TEXT_STYLE", "Text style does not exist.");
                var record = c.Read<TextStyleTableRecord>(table[name]);
                if (record.IsDependent || record.IsShapeFile)
                    throw new Fault("PROTECTED_OBJECT", "Invalid style for ordinary text.");
                op.TextStyle = record.ObjectId;
                op.Expected["text_style"] = record.Name;
            }
        }

        private static void SetHatch(DrawingContext c, Mutation op, Obj s, Hatch old)
        {
            string pattern = s.Str("pattern", old == null ? "SOLID" : old.PatternName).ToUpperInvariant();
            if (pattern != "SOLID" && !new[] { "ANSI31", "ANSI32", "ANSI33", "ANSI34", "ANSI35", "ANSI36", "ANSI37", "ANSI38", "CROSS", "NET", "GRAVEL", "BRICK" }.Contains(pattern))
                throw Fault.Invalid("Unsupported predefined hatch pattern.");
            if (pattern == "SOLID" && (s.Has("pattern_scale") || s.Has("pattern_angle")))
                throw Fault.Invalid("A solid fill has no editable hatch spacing or angle.");
            if (old != null && (old.Associative || old.NumberOfLoops < 1 || old.NumberOfLoops > 33 || old.HatchObjectType != HatchObjectType.HatchObject))
                throw new Fault("PROTECTED_HATCH", "Only bounded non-associative pattern hatches may be edited.");
            double scale = Size(s, "pattern_scale", old?.PatternScale ?? 1);
            double angle = Angle(s, "pattern_angle", old?.PatternAngle ?? 0);
            op.Expected["pattern"] = pattern;
            op.Expected["associative"] = false;
            op.Expected["loops"] = old?.NumberOfLoops ?? 1;
            if (pattern != "SOLID")
            {
                op.Expected["pattern_scale"] = scale;
                op.Expected["pattern_angle"] = angle;
            }
            void Configure(Hatch hatch)
            {
                hatch.SetHatchPattern(HatchPatternType.PreDefined, pattern);
                if (pattern != "SOLID")
                {
                    hatch.PatternScale = scale;
                    hatch.PatternAngle = angle;
                    hatch.SetHatchPattern(HatchPatternType.PreDefined, pattern);
                }
            }
            Entity source = old;
            if (old == null)
            {
                source = c.Find(HandleValue(s.Str("boundary_handle"))) ?? throw new Fault("NOT_FOUND", "Missing hatch boundary in target space.");
                if (!(source is Circle) && !(source is Polyline))
                    throw Fault.Invalid("Expected a circle or closed lightweight polyline boundary.");
                if (source.IsAProxy || !source.Visible)
                    throw new Fault("PROTECTED_OBJECT", "Invalid hatch boundary.");
                c.WritableLayer(source.Layer);
                if ((string)Snapshot.EntityData(c, source)["etag"] != s.Str("boundary_etag", null, 64))
                    throw new Fault("STALE_ENTITY", "Boundary changed after it was selected.");
                double z;
                if (source is Circle circle)
                {
                    if (!circle.Normal.IsEqualTo(Vector3d.ZAxis))
                        throw Fault.Invalid("Boundary must lie in a WCS XY plane.");
                    z = circle.Center.Z;
                }
                else
                {
                    var poly = (Polyline)source;
                    if (!poly.Normal.IsEqualTo(Vector3d.ZAxis) || !poly.Closed || poly.HasBulges ||
                       poly.NumberOfVertices < 3 || poly.NumberOfVertices > 512 || !IsSimple(poly))
                        throw Fault.Invalid("Hatching requires a simple straight closed XY boundary with 3..512 vertices.");
                    z = poly.Elevation;
                }
                ObjectId boundary = source.ObjectId;
                double area = ((Curve)source).Area;
                if (!(area > 1e-8) || double.IsInfinity(area))
                    throw Fault.Invalid("Boundary area is too small or invalid.");
                var holes = new System.Collections.Generic.List<Curve>();
                if (s.Has("holes"))
                {
                    foreach (var item in s.Objects("holes", 1, 32))
                    {
                        item.Only("handle", "etag");
                        var curve = c.Find(HandleValue(item.Str("handle"))) as Curve;
                        if (curve == null || !curve.Visible || curve.ObjectId == boundary || !NormalForHatch(curve, z))
                            throw Fault.Invalid("Invalid XY hole boundary.");
                        c.WritableLayer(curve.Layer);
                        if ((string)Snapshot.EntityData(c, curve)["etag"] != item.Str("etag"))
                            throw new Fault("STALE_ENTITY", "Hole changed.");
                        if (!Inside((Curve)source, curve.StartPoint) || Analysis.Intersections((Curve)source, curve, Intersect.OnBothOperands).Length != 0 ||
                            holes.Any(h => h.ObjectId == curve.ObjectId || Inside(h, curve.StartPoint) || Inside(curve, h.StartPoint) || Analysis.Intersections(h, curve, Intersect.OnBothOperands).Length != 0))
                            throw Fault.Invalid("Holes must be strictly inside the boundary, disjoint and not nested.");
                        area -= curve.Area;
                        holes.Add(curve);
                    }
                    if (!(area > 1e-8))
                        throw Fault.Invalid("Invalid net area.");
                    op.Expected["loops"] = holes.Count + 1;
                }
                op.Factory = _ => new Hatch();
                op.AfterAppend = (_, e) =>
                {
                    var hatch = (Hatch)e;
                    hatch.Normal = Vector3d.ZAxis;
                    hatch.Elevation = z;
                    Configure(hatch);
                    hatch.Associative = false;
                    using (var ids = new ObjectIdCollection(new[] { boundary }))
                        hatch.AppendLoop(HatchLoopTypes.External, ids);
                    foreach (var hole in holes)
                        using (var ids = new ObjectIdCollection(new[] { hole.ObjectId }))
                            hatch.AppendLoop(HatchLoopTypes.Default, ids);
                    hatch.EvaluateHatch(true);
                };
                op.ExtraCheck = (_, e) =>
                {
                    double actual = ((Hatch)e).Area;
                    if (Math.Abs(actual - area) > Math.Max(1e-7, 1e-9 * area))
                        throw new Fault("VERIFY_FAILED", "Hatch and boundary areas differ.");
                };
            }
            else
            {
                op.Configure = (_, e) => { var h = (Hatch)e; Configure(h); h.EvaluateHatch(true); };
            }
            if (pattern != "SOLID")
            {
                var ex = source.GeometricExtents;
                if (ex.MinPoint.DistanceTo(ex.MaxPoint) / scale > 10000)
                    throw Fault.Invalid("Pattern density is too high for this boundary. Increase pattern_scale.");
            }
        }

        private static bool NormalForHatch(Curve curve, double z)
        {
            if (curve is Circle circle)
                return circle.Normal.IsEqualTo(Vector3d.ZAxis) && Math.Abs(circle.Center.Z - z) < 1e-8;
            return curve is Polyline poly && poly.Normal.IsEqualTo(Vector3d.ZAxis) && poly.Closed && !poly.HasBulges &&
                Math.Abs(poly.Elevation - z) < 1e-8 && poly.NumberOfVertices >= 3 && poly.NumberOfVertices <= 512 && IsSimple(poly);
        }
        private static bool Inside(Curve outer, Point3d pt)
        {
            if (outer is Circle circle)
                return circle.Center.DistanceTo(pt) < circle.Radius - 1e-8;
            var poly = (Polyline)outer;
            bool inside = false;
            for (int i = 0; i < poly.NumberOfVertices; i++)
            {
                var a = poly.GetPoint3dAt(i);
                var b = poly.GetPoint3dAt((i + 1) % poly.NumberOfVertices);
                if ((a.Y > pt.Y) != (b.Y > pt.Y) && pt.X < a.X + (b.X - a.X) * (pt.Y - a.Y) / (b.Y - a.Y))
                    inside = !inside;
            }
            return inside;
        }
        private static bool IsSimple(Polyline poly)
        {
            int n = poly.NumberOfVertices;
            var p = Enumerable.Range(0, n).Select(poly.GetPoint2dAt).ToArray();
            double Cross(Point2d a, Point2d b, Point2d c) => (b.X - a.X) * (c.Y - a.Y) - (b.Y - a.Y) * (c.X - a.X);
            for (int i = 0; i < n; i++)
            {
                var a = p[i];
                var b = p[(i + 1) % n];
                if (a.GetDistanceTo(b) < MinLength)
                    return false;
                for (int j = i + 2; j < n; j++)
                {
                    if (i == 0 && j == n - 1)
                        continue;
                    var c = p[j];
                    var d = p[(j + 1) % n];
                    if (Math.Max(a.X, b.X) < Math.Min(c.X, d.X) || Math.Min(a.X, b.X) > Math.Max(c.X, d.X) ||
                       Math.Max(a.Y, b.Y) < Math.Min(c.Y, d.Y) || Math.Min(a.Y, b.Y) > Math.Max(c.Y, d.Y))
                        continue;
                    if (Cross(a, b, c) * Cross(a, b, d) <= 0 && Cross(c, d, a) * Cross(c, d, b) <= 0)
                        return false;
                }
            }
            return true;
        }
    }
}

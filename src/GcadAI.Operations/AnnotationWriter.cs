// Adapted from AI-GCAD Bridge 0.8.0 for GcadAI 2026.
#nullable disable
using System;
using System.Linq;
using Gssoft.Gscad.DatabaseServices;
using Gssoft.Gscad.Geometry;
using static GcadAI.Operations.Coordinates;

namespace GcadAI.Operations
{
    internal static partial class Writer
    {
        private static void ApplyDimensionStyle(DrawingContext c, Mutation op, Obj s)
        {
            if (!s.Has("dim_style"))
                return;
            var t = c.Read<DimStyleTable>(c.Db.DimStyleTableId);
            string name = s.Str("dim_style");
            if (!t.Has(name) || c.Read<DimStyleTableRecord>(t[name]).IsDependent)
                throw Fault.Invalid("Unknown local dimension style.");
            ObjectId id = t[name];
            op.Configure += (_, e) => { if (e is Leader l) l.DimensionStyle = id; else ((Dimension)e).DimensionStyle = id; };
            op.Expected["dim_style"] = c.Read<DimStyleTableRecord>(id).Name;
        }
        private static void Annotate(DrawingContext c, Mutation op, Obj s, Entity old)
        {
            string text = s.Has("text") ? SafeText(s["text"], "text", 1024, op.Kind != "MLeader") : "";
            if (old == null && op.Kind is ("RadialDimension" or "DiametricDimension" or "Point3AngularDimension"))
            {
                if (text is not ("" or "<>"))
                    throw Fault.Invalid("Use the native dimension measurement. Literal text overrides are not allowed.");
                op.ExtraCheck = (_, e) =>
                {
                    var dim = (Dimension)e;
                    if (dim.DimensionText is not (null or "" or "<>") || !double.IsFinite(dim.Measurement))
                        throw new Fault("VERIFY_FAILED", "Measurement is missing or masked by a text override.");
                };
            }
            if (s.Has("text"))
                op.Expected["text"] = text;
            if (op.Kind == "Leader" || op.Kind == "MLeader")
            {
                if (old is MLeader previous && s.Has("branch"))
                {
                    EditBranch(op, previous, s.Map("branch"));
                    return;
                }
                Point3d[] pts = null;
                Point3d[][] lines = null;
                if (old == null)
                {
                    lines = ParseBranches(s);
                    pts = lines[0];
                    op.VertexCount = lines.Sum(line => line.Length);
                }
                if (op.Kind == "Leader")
                {
                    bool arrow = s.Bool("arrow", true);
                    if (old == null)
                    {
                        op.Factory = _ => new Leader();
                        op.Expected["vertices"] = pts.Select(XYZ).ToArray();
                    }
                    if (old == null || s.Has("arrow"))
                        op.Expected["arrow"] = arrow;
                    op.Configure = (_, e) =>
                    {
                        var l = (Leader)e;
                        if (pts != null)
                            foreach (var p in pts)
                                l.AppendVertex(p);
                        if (pts != null || s.Has("arrow"))
                            l.HasArrowHead = arrow;
                    };
                    ApplyDimensionStyle(c, op, s);
                    if (s.Has("dim_scale"))
                    {
                        double scale = s.Num("dim_scale", null, 1e-6, 10000);
                        op.Configure += (_, e) => ((Leader)e).Dimscale = scale;
                        op.Expected["dim_scale"] = scale;
                    }
                }
                else
                {
                    if (old == null && !s.Has("text"))
                        throw Fault.Invalid("MLeader requires text.");
                    if (old is MLeader before && before.ContentType != ContentType.MTextContent)
                        throw Fault.Invalid("Only text leaders can be edited.");
                    var style = c.Db.MLeaderstyle;
                    if (s.Has("leader_style"))
                    {
                        var dict = c.Read<DBDictionary>(c.Db.MLeaderStyleDictionaryId);
                        var name = s.Str("leader_style");
                        if (!dict.Contains(name))
                            throw Fault.Invalid("Unknown multileader style.");
                        style = dict.GetAt(name);
                    }
                    var height = Size(s, "height", 2.5);
                    if (old == null)
                    {
                        op.Factory = _ => new MLeader();
                        op.Expected["leader_lines"] = lines.Length;
                        op.Expected["text_position"] = XYZ(pts.Last());
                        op.ExtraCheck = (_, e) =>
                        {
                            var ml = (MLeader)e;
                            var actual = AnnotationGeometry.ReadBranches(ml);
                            foreach (var line in lines)
                            {
                                var found = actual.Select(row => (double[][])row["vertices"]).Where(v =>
                                    v.Length == line.Length && Verification.Difference(v[0], XYZ(line[0]), 1e-7) == null).ToArray();
                                if (found.Length != 1 || line.Take(line.Length - 1).Where((p, i) =>
                                    Verification.Difference(XYZ(p), found[0][i], 1e-7) != null).Any())
                                    throw new Fault("VERIFY_FAILED", "MLeader arrow or bend mismatch. " +
                                        System.Text.Json.JsonSerializer.Serialize(new
                                        {
                                            expected = lines.Select(v => v.Select(XYZ).ToArray()).ToArray(),
                                            actual,
                                            text_position = XYZ(ml.TextLocation)
                                        }));
                            }
                        };
                    }
                    op.Configure = (ctx, e) =>
                    {
                        var l = (MLeader)e;
                        if (pts != null)
                        {
                            l.MLeaderStyle = style;
                            l.ContentType = ContentType.MTextContent;
                        }
                        using (var m = pts != null ? new MText() : l.MText)
                        {
                            if (pts != null)
                                m.SetDatabaseDefaults(ctx.Db);
                            if (s.Has("text"))
                                m.Contents = text;
                            if (pts != null || s.Has("height"))
                            {
                                m.TextHeight = height;
                                l.TextHeight = height;
                            }
                            l.MText = m;
                        }
                        if (pts != null)
                        {
                            var leader = l.AddLeader();
                            var indices = new int[lines.Length];
                            for (int j = 0; j < lines.Length; j++)
                            {
                                var line = lines[j];
                                int index = indices[j] = l.AddLeaderLine(leader);
                                // A second line can already have the shared landing vertex.
                                // Prepend only the missing points, then set their exact positions.
                                int initial = j == 0 ? 0 : l.VerticesCount(index);
                                if (initial == 0)
                                {
                                    l.AddFirstVertex(index, line[0]);
                                    for (int i = 1; i < line.Length; i++) l.AddLastVertex(index, line[i]);
                                }
                                else
                                {
                                    for (int i = line.Length - initial - 1; i >= 0; i--) l.AddFirstVertex(index, line[i]);
                                }
                            }
                            l.TextLocation = pts.Last();
                            if (lines.Length > 1)
                                for (int j = 0; j < lines.Length; j++)
                                {
                                    int index = indices[j];
                                    var line = lines[j];
                                    if (l.VerticesCount(index) != line.Length) continue; // ExtraCheck will log the mismatch.
                                    for (int i = 0; i < line.Length - 1; i++)
                                        if (l.GetVertex(index, i).DistanceTo(line[i]) > 1e-8)
                                            l.SetVertex(index, i, line[i]);
                                }
                        }
                    };
                    if (old == null || s.Has("height"))
                        op.Expected["height"] = height;
                }
                return;
            }
            if (old != null)
            {
                if (s.Has("text"))
                    op.Configure = (_, e) => ((Dimension)e).DimensionText = text;
                ApplyDimensionStyle(c, op, s);
                return;
            }
            var styleId = c.Db.Dimstyle;
            var points = s.Keys.Where(key => new[] { "center", "chord", "far_chord", "position", "origin", "leader_end", "start", "end", "second_start", "second_end", "arc_point" }.Contains(key)).Select(key => Pt(s, key)).ToArray();
            if (points.Any(p => Math.Abs(p.Z - points[0].Z) > 1e-8))
                throw Fault.Invalid("Coplanar XY points required.");
            if (op.Kind == "RadialDimension" || op.Kind == "DiametricDimension")
            {
                bool rad = op.Kind == "RadialDimension";
                var a = Pt(s, rad ? "center" : "chord");
                var b = Pt(s, rad ? "chord" : "far_chord");
                RequireDistinct(a, b, "Diameter or radius");
                double len = s.Num("leader_length", 0, 0, 1e8);
                if (rad)
                    op.Factory = _ => new RadialDimension(a, b, len, text, styleId);
                else
                    op.Factory = _ => new DiametricDimension(a, b, len, text, styleId);
                op.Expected[rad ? "center" : "chord"] = XYZ(a);
                op.Expected[rad ? "chord" : "far_chord"] = XYZ(b);
                op.Expected["measurement"] = a.DistanceTo(b);
                op.Expected["dim_lfac"] = 1d;
            }
            else if (op.Kind == "OrdinateDimension")
            {
                var a = Pt(s, "position");
                var b = Pt(s, "leader_end");
                RequireDistinct(a, b, "Leader");
                var axis = s.Str("axis");
                if (axis != "X" && axis != "Y")
                    throw Fault.Invalid("Axis must be X or Y.");
                var origin = s.Has("origin") ? Pt(s, "origin") : new Point3d(0, 0, a.Z);
                op.Factory = _ => new OrdinateDimension(axis == "X", a, b, text, styleId) { Origin = origin };
                op.Expected["axis"] = axis;
                op.Expected["position"] = XYZ(a);
            }
            else
            {
                var a = Pt(s, "start");
                var b = Pt(s, "end");
                var arc = Pt(s, "arc_point");
                RequireDistinct(a, b, "Extension points");
                if (op.Kind == "LineAngularDimension2")
                {
                    var u = Pt(s, "second_start");
                    var v = Pt(s, "second_end");
                    RequireDistinct(u, v, "Second line");
                    if ((b - a).IsParallelTo(v - u))
                        throw Fault.Invalid("Parallel lines have no unique angular vertex.");
                    op.Factory = _ => new LineAngularDimension2(a, b, u, v, arc, text, styleId);
                }
                else
                {
                    var center = Pt(s, "center");
                    RequireDistinct(a, center, "First ray");
                    RequireDistinct(b, center, "Second ray");
                    RequireDistinct(arc, center, "Arc point");
                    if (op.Kind == "ArcDimension")
                    {
                        if (Math.Abs(center.DistanceTo(a) - center.DistanceTo(b)) > 1e-7)
                            throw Fault.Invalid("Inconsistent radii.");
                        op.Factory = _ => new ArcDimension(center, a, b, arc, text, styleId);
                    }
                    else
                    {
                        if ((a - center).IsParallelTo(b - center))
                            throw Fault.Invalid("Collinear rays.");
                        // The native layout may slide ArcPoint along the arc. Check the
                        // selected sector and radius, not its incidental polar angle.
                        double Sweep(Point3d point)
                        {
                            var u = a - center;
                            var v = point - center;
                            double angle = Math.Atan2(u.CrossProduct(v).Z, u.DotProduct(v));
                            return angle < 0 ? angle + 2 * Math.PI : angle;
                        }
                        double sweep = Sweep(b), at = Sweep(arc);
                        if (Math.Min(at, 2 * Math.PI - at) < 1e-9 || Math.Abs(at - sweep) < 1e-9)
                            throw Fault.Invalid("The arc point must unambiguously select an angular sector.");
                        bool forward = at < sweep;
                        op.Expected["center"] = XYZ(center);
                        op.Expected["measurement"] = forward ? sweep : 2 * Math.PI - sweep;
                        op.ExtraCheck += (_, e) =>
                        {
                            var point = ((Point3AngularDimension)e).ArcPoint;
                            double radius = center.DistanceTo(point);
                            if (!double.IsFinite(radius) || Math.Abs(radius - center.DistanceTo(arc)) > 1e-7 ||
                                Math.Abs(point.Z - center.Z) > 1e-8 || (Sweep(point) < sweep) != forward)
                                throw new Fault("VERIFY_FAILED", "Dimension sector or arc radius changed.");
                        };
                        op.Factory = _ => new Point3AngularDimension(center, a, b, arc, text, styleId);
                    }
                }
                op.Expected["start"] = XYZ(a);
                op.Expected["end"] = XYZ(b);
            }
            ApplyDimensionStyle(c, op, s);
        }
    }
}

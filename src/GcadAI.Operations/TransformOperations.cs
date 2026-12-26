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
    internal sealed partial class OperationBatch
    {
        private static IEnumerable<Matrix3d> Matrices(Obj o, string op)
        {
            switch (op)
            {
                case "offset":
                    o.Only("op", "targets", "distance");
                    Require(Math.Abs(o.Num("distance")) > 1e-7, "Offset must be nonzero.");
                    break;
                case "copy":
                case "move":
                    o.Only("op", "targets", "delta");
                    var d = Pt(o, "delta") - Point3d.Origin;
                    Require(d.Length > 1e-7, "Zero displacement.");
                    yield return Matrix3d.Displacement(d);
                    break;
                case "rotate":
                    o.Only("op", "targets", "center", "angle", "copy");
                    var a = o.Num("angle", null, -Math.PI * 2, Math.PI * 2);
                    Require(Math.Abs(Math.Sin(a / 2)) > 1e-10, "Zero rotation.");
                    yield return Matrix3d.Rotation(a, Vector3d.ZAxis, Pt(o, "center"));
                    break;
                case "scale":
                    o.Only("op", "targets", "center", "factor", "copy");
                    double factor = o.Num("factor", null, 1e-6, 1e6);
                    Require(!Near(factor, 1), "Unit scale.");
                    yield return Matrix3d.Scaling(factor, Pt(o, "center"));
                    break;
                case "mirror":
                    o.Only("op", "targets", "start", "end", "copy");
                    Point3d start = Pt(o, "start"), end = Pt(o, "end");
                    Distinct(start, end);
                    Require(Near(start.Z, end.Z), "Mirror line must be in XY.");
                    using (var plane = new Plane(start, (end - start).CrossProduct(Vector3d.ZAxis).GetNormal()))
                        yield return Matrix3d.Mirroring(plane);
                    break;
                case "array_rect":
                    o.Only("op", "targets", "rows", "columns", "row_spacing", "column_spacing");
                    int rows = o.Int("rows", 1, 10000), cols = o.Int("columns", 1, 10000);
                    double dy = o.Num("row_spacing", 0), dx = o.Num("column_spacing", 0);
                    Require((rows == 1 || !Near(dy, 0)) && (cols == 1 || !Near(dx, 0)), "Invalid array dimensions or spacing.");
                    for (int r = 0; r < rows; r++)
                        for (int i = 0; i < cols; i++)
                            if (r + i != 0)
                                yield return Matrix3d.Displacement(new Vector3d(i * dx, r * dy, 0));
                    break;
                case "array_polar":
                    o.Only("op", "targets", "count", "angle", "center", "rotate_items", "base_point");
                    var center = Pt(o, "center");
                    int n = o.Int("count", 2, 10000);
                    double arc = o.Num("angle", Math.PI * 2, -Math.PI * 2, Math.PI * 2);
                    Require(!Near(arc, 0), "Zero sweep.");
                    bool rotate = o.Bool("rotate_items", true);
                    Require(!rotate || !o.Has("base_point"), "base_point applies only when rotate_items is false.");
                    var step = arc / (Near(Math.Abs(arc), 2 * Math.PI) ? n : n - 1);
                    for (int i = 1; i < n; i++)
                    {
                        var rot = Matrix3d.Rotation(step * i, Vector3d.ZAxis, center);
                        if (rotate)
                            yield return rot;
                        else
                        {
                            var basePt = Pt(o, "base_point");
                            Distinct(basePt, center);
                            yield return Matrix3d.Displacement(basePt.TransformBy(rot) - basePt);
                        }
                    }
                    break;
            }
        }
        // Never pass a collapsing circle or arc to the native offset kernel. This method
        // runs during preview and again under the modal document lock, before Apply().
        private void RoundOffset(DrawingContext c, Entity source, double distance)
        {
            var circle = source as Circle;
            var arc = source as Arc;
            bool isCircle = circle != null;
            var center = circle != null ? circle.Center : arc.Center;
            var normal = circle != null ? circle.Normal : arc.Normal;
            double radius;
            try
            {
                radius = OffsetLimits.Radius(circle != null ? circle.Radius : arc.Radius, distance);
            }
            catch (Fault ex)
            {
                ex.Details["handle"] = DrawingContext.Hex(source.Handle);
                ex.Details["radius"] = circle != null ? circle.Radius : arc.Radius;
                ex.Details["distance"] = distance;
                throw;
            }
            Require(XYZ(center).All(v => Math.Abs(v) <= 1e12) && normal.Length > 1e-10 &&
                !double.IsInfinity(normal.Length), "Invalid curve frame.");
            double start = arc?.StartAngle ?? 0, end = arc?.EndAngle ?? 0;
            double thickness = circle != null ? circle.Thickness : arc.Thickness;
            Require(Math.Abs(thickness) <= 1e12 && Math.Abs(start) <= 2 * Math.PI &&
                Math.Abs(end) <= 2 * Math.PI && (arc == null || start != end), "Invalid arc angles or thickness.");
            if (circle != null)
            {
                // A circle's WCS extent on each axis is the radius projected into its plane.
                var axis = normal.GetNormal();
                var origin = XYZ(center);
                var components = new[] { axis.X, axis.Y, axis.Z };
                for (int i = 0; i < 3; i++)
                {
                    double n = components[i];
                    double span = radius * Math.Sqrt(Math.Max(0, 1 - n * n));
                    Require(Math.Max(Math.Abs(origin[i]), Math.Abs(origin[i] + n * thickness)) + span <= 1e12,
                        "Offset circle outside the supported coordinate range.");
                }
            }
            Reserve(1);
            actions.Add(() =>
            {
                Entity result = isCircle
                    ? (Entity)new Circle(center, normal, radius)
                    : new Arc(center, normal, radius, start, end);
                try
                {
                    result.SetPropertiesFrom(source);
                    if (result is Circle disk) disk.Thickness = thickness;
                    else ((Arc)result).Thickness = thickness;
                    Append(c, result);
                    long id = result.Handle.Value;
                    checks.Add(ctx =>
                    {
                        var found = ctx.Find(id);
                        if (isCircle)
                            return found is Circle round && Near(round.Radius, radius) &&
                                round.Center.IsEqualTo(center) && round.Normal.IsEqualTo(normal) && Near(round.Thickness, thickness);
                        return found is Arc part && Near(part.Radius, radius) && part.Center.IsEqualTo(center) &&
                            part.Normal.IsEqualTo(normal) && Near(part.Thickness, thickness) &&
                            Near(Math.Sin((part.StartAngle - start) / 2), 0) && Near(Math.Sin((part.EndAngle - end) / 2), 0);
                    });
                }
                finally { if (!result.IsDisposed && result.ObjectId.IsNull) result.Dispose(); }
            });
        }

        // Probe the native output on a read-open source, without appending or erasing.
        // Do not keep transient DBObjects past the transaction that produced them.
        // The locked preparation repeats the probe. Apply must match the reserved count.
        private int CurveParts(DrawingContext c, Entity source, Obj o, int? expected)
        {
            using (var parts = ((Curve)source).GetOffsetCurves(o.Num("distance")))
            {
                try
                {
                    int count = parts.Count;
                    Require(count > 0, "No valid result.");
                    if (expected.HasValue)
                        Require(expected.Value == count, "Output count changed after preflight.");
                    else
                        Reserve(count);
                    foreach (DBObject item in parts)
                    {
                        Require(item is Entity child && Simple(child) && item.ObjectId.IsNull, "Unexpected output entity.");
                        var part = (Entity)item;
                        part.SetPropertiesFrom(source);
                        c.WritableLayer(part.Layer);
                        var extents = Snapshot.Bounds(part);
                        if (extents != null)
                            foreach (var pt in extents)
                                ValidatePosition(new Point3d(pt[0], pt[1], pt[2]));
                        if (expected.HasValue)
                            Append(c, part);
                    }
                    return count;
                }
                finally
                {
                    foreach (DBObject item in parts)
                        if (!item.IsDisposed && item.ObjectId.IsNull)
                            item.Dispose();
                }
            }
        }

        private void Transform(DrawingContext c, Obj o, string op)
        {
            // Do not retain arrays of thousands of Matrix3d structs. Validate array
            // arguments once and stream a fresh iterator for bounds and execution.
            IEnumerable<Matrix3d> matrices;
            int matrixCount;
            if (op == "array_rect" || op == "array_polar")
            {
                matrices = Matrices(o, op);
                using (var first = matrices.GetEnumerator())
                    Require(first.MoveNext(), "An array needs at least one copy.");
                matrixCount = WriteArguments.ArrayCount(o) - 1;
            }
            else
            {
                var single = Matrices(o, op).ToArray();
                matrices = single;
                matrixCount = single.Length;
            }
            bool copies = op == "copy" || op.StartsWith("array_", StringComparison.Ordinal) || op == "offset" || o.Bool("copy", op == "mirror");
            var targets = Targets(c, o, !copies);
            if (copies)
                Reserve(checked(targets.Length * matrixCount));
            foreach (var e in targets)
            {
                bool block = e.GetType() == typeof(BlockReference);
#if GCADAI_CONTROLLED
                if (e is Ellipse or DBPoint || ((op is "offset" or "array_rect" or "array_polar" or "mirror") && e is not Circle))
                    throw new Fault("UNSUPPORTED_OPERATION", "该变换与对象的组合未通过受控版验证。");
#endif
                if (e is Polyline poly)
                    vertexBudget += (long)poly.NumberOfVertices * Math.Max(matrixCount, 1);
                Require(vertexBudget <= 250000, "Vertex limit exceeded.");
                Require((Simple(e) || block) && !e.HasFields && !e.IsAProxy, "Unsupported or field-backed entity.");
                c.WritableLayer(e.Layer);
                if (block)
                {
                    blockBudget.Include(matrixCount, 0);
                    var b = (BlockReference)e;
                    BlockReader.GuardReference(c, b);
                    var def = c.Read<BlockTableRecord>(b.BlockTableRecord);
                    Writer.GuardTree(c, def);
                    Require(b.AttributeCollection.Count == 0, "Use local plain blocks without attributes.");
                }
                if (op == "offset")
                {
                    if (e is Circle || e is Arc)
                    {
                        RoundOffset(c, e, o.Num("distance"));
                        AffectedCount++;
                        continue;
                    }
                    Require(e is Line || e is Polyline, "Unsupported offset curve.");
                    if (e is Line line) Require(line.Length > 0, "Cannot offset a zero-length line.");
                    if (e is Polyline path) Require(path.NumberOfVertices >= 2 && path.Length > 0, "Empty offset path.");
                }
                if (op == "offset")
                {
                    int count = CurveParts(c, e, o, null);
                    AffectedCount += count;
                    actions.Add(() => CurveParts(c, e, o, count));
                    continue;
                }
                AffectedCount += matrixCount;
                if (matrixCount > 0)
                {
                    var anchor = Anchor(e);
                    // Check the exact transformed anchor and, for translations, the complete bounds.
                    // This must happen during preview and again before the first write.
                    var extents = op == "copy" || op == "move" || op == "array_rect" ? Snapshot.Bounds(e) : null;
                    foreach (var matrix in matrices)
                    {
                        ValidatePosition(anchor.TransformBy(matrix));
                        if (extents != null)
                            foreach (var pt in extents)
                                ValidatePosition(new Point3d(pt[0], pt[1], pt[2]).TransformBy(matrix));
                    }
                }
                actions.Add(() =>
                {
                    foreach (var m in matrices)
                    {
                        var expected = Anchor(e).TransformBy(m);
                        Entity item;
                        if (copies)
                        {
                            item = e.GetTransformedCopy(m);
                            Append(c, item);
                        }
                        else
                        {
                            item = Write(c, e);
                            item.TransformBy(m);
                            Changed(c, item);
                        }
                        long h = item.Handle.Value;
                        checks.Add(ctx => Anchor(ctx.Find(h)).DistanceTo(expected) < 1e-6);
                    }
                });
            }
        }
        private static void ValidatePosition(Point3d p)
        {
            Require(Math.Abs(p.X) <= 1e12 && Math.Abs(p.Y) <= 1e12 && Math.Abs(p.Z) <= 1e12,
                "Transformed object outside the supported coordinate range.");
        }
        private static Point3d Anchor(Entity e)
        {
            if (e is Circle circle)
                return circle.Center;
            if (e is Ellipse ell)
                return ell.Center;
            if (e is Curve curve)
                return curve.StartPoint;
            if (e is DBPoint pt)
                return pt.Position;
            if (e is BlockReference block)
                return block.Position;
            if (e is MText mt)
                return mt.Location;
            var t = (DBText)e;
            return t.IsDefaultAlignment ? t.Position : t.AlignmentPoint;
        }
        private void EditCurve(DrawingContext c, Obj o, string op)
        {
            o.Only("op", "targets", "boundary", "end");
            var boundary = Pin(c, o.Map("boundary"), false) as Curve;
            Require(Analysis.Supported(boundary), "Expected a finite cutting curve.");
            string side = o.Str("end");
            Require(side == "start" || side == "end", "Choose start or end.");
            foreach (var entity in Targets(c, o, true, 512))
            {
                Require((entity is Line || entity is Arc || entity is Polyline) && !entity.HasFields, "Endpoint edits support lines, XY arcs and open straight polylines.");
                var curve = (Curve)entity;
                long h = entity.Handle.Value;
                var tip = side == "end" ? curve.EndPoint : curve.StartPoint;
                Point3d next;
                if (curve is Arc arc)
                {
                    Require(arc.Normal.IsEqualTo(Vector3d.ZAxis), "Arc must be in WCS XY.");
                    double Turn(double start, double finish) => (finish - start + Math.PI * 2) % (Math.PI * 2);
                    double Angle(Point3d pt) => Math.Atan2(pt.Y - arc.Center.Y, pt.X - arc.Center.X);
                    double Sweep(Point3d pt) => side == "end" ? Turn(Angle(arc.StartPoint), Angle(pt)) : Turn(Angle(pt), Angle(arc.EndPoint));
                    var old = Sweep(tip);
                    using (var whole = new Circle(arc.Center, Vector3d.ZAxis, arc.Radius))
                    {
                        var hits = Analysis.Intersections(whole, boundary, Intersect.OnBothOperands)
                            .Where(p => Sweep(p) > 1e-9 && (op == "extend" ? Sweep(p) > old + 1e-9 : Sweep(p) < old - 1e-9))
                            .OrderBy(p => Math.Abs(Sweep(p) - old)).ToArray();
                        Require(hits.Length > 0, "No valid arc intersection.");
                        next = hits[0];
                    }
                    double a = Turn(0, Angle(next));
                    actions.Add(() => { var item = Write(c, arc); if (side == "end") item.EndAngle = a; else item.StartAngle = a; Changed(c, item); });
                }
                else
                {
                    var origin = side == "end" ? curve.StartPoint : curve.EndPoint;
                    if (curve is Polyline pl)
                    {
                        Require(!pl.HasBulges && !pl.Closed && pl.NumberOfVertices >= 2 && pl.Normal.IsEqualTo(Vector3d.ZAxis), "Expected an open straight XY polyline.");
                        origin = pl.GetPoint3dAt(side == "end" ? pl.NumberOfVertices - 2 : 1);
                    }
                    Distinct(origin, tip);
                    var dir = (tip - origin).GetNormal();
                    using (var segment = new Line(origin, tip))
                    {
                        var candidates = Analysis.Intersections(segment, boundary, op == "extend" ? Intersect.ExtendThis : Intersect.OnBothOperands)
                            .Where(x => (x - origin).DotProduct(dir) > 1e-7 && (op == "extend" ? (x - tip).DotProduct(dir) > 1e-7 : (tip - x).DotProduct(dir) > 1e-7))
                            .OrderBy(x => x.DistanceTo(tip)).ToArray();
                        Require(candidates.Length > 0, "No valid intersection on the requested terminal segment.");
                        next = candidates[0];
                    }
                    actions.Add(() =>
                    {
                        var item = Write(c, curve);
                        if (item is Polyline poly)
                            poly.SetPointAt(side == "end" ? poly.NumberOfVertices - 1 : 0, new Point2d(next.X, next.Y));
                        else if (side == "end")
                            item.EndPoint = next;
                        else
                            item.StartPoint = next;
                        Changed(c, item);
                    });
                }
                details.Last()["endpoints"] = (details.Last().Get("endpoints") as Obj) ?? new Obj();
                details.Last().Map("endpoints")[h.ToString("X")] = XYZ(next);
                checks.Add(ctx => ctx.Find(h) is Curve found && (side == "end" ? found.EndPoint : found.StartPoint).DistanceTo(next) < 1e-7);
            }
        }
    }
}

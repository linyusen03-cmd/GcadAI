// Adapted from AI-GCAD Bridge 0.8.0 for GcadAI 2026.
#nullable disable
using System;
using System.Collections.Generic;
using Gssoft.Gscad.DatabaseServices;
using Gssoft.Gscad.Geometry;
using static GcadAI.Operations.DrawingContext;
using static GcadAI.Operations.Coordinates;

namespace GcadAI.Operations
{
    /// <summary>Read-only centerlines and outlines in WCS. Never explode a live block reference.</summary>
    internal sealed class CurveTrace
    {
        private readonly DrawingContext ctx;
        private readonly double error;
        private readonly List<Obj> paths = new List<Obj>();
        private readonly List<Obj> omissions = new List<Obj>();
        private readonly HashSet<ObjectId> stack = new HashSet<ObjectId>();
        private int points, objects, labels;
        private CurveTrace(DrawingContext context, double tolerance)
        {
            ctx = context;
            error = tolerance;
        }

        public static Obj Read(DrawingContext c, Entity entity, double tolerance)
        {
            var tracer = new CurveTrace(c, tolerance);
            tracer.Walk(entity, Matrix3d.Identity, entity.Layer, "", 0);
            return new Obj
            {
                ["coordinates"] = "WCS",
                ["max_chord_error"] = tolerance,
                ["paths"] = tracer.paths,
                ["skipped"] = tracer.omissions,
                ["labels_ignored"] = tracer.labels,
                ["points"] = tracer.points
            };
        }

        private static Fault Limit() => new Fault("TRACE_LIMIT", "Limit per top-level entity is 8 nesting levels, 10000 objects and 50000 points.");
        private static double UpperBound(Matrix3d m)
        {
            double a = Vector3d.XAxis.TransformBy(m).Length;
            double b = Vector3d.YAxis.TransformBy(m).Length;
            double c = Vector3d.ZAxis.TransformBy(m).Length;
            return Math.Sqrt(a * a + b * b + c * c);
        }
        private int Segments(double radius, double sweep, Matrix3d m)
        {
            if (error <= 0)
                throw new Fault("TOLERANCE_REQUIRED", "Provide chord_tolerance in drawing units to trace curves.");
            // The Frobenius norm bounds the largest stretch of any affine block transform.
            // Bound the sagitta before transformation, including mirrored/nonuniform scales.
            double r = Math.Abs(radius) * UpperBound(m);
            if (!(r > 0) || double.IsInfinity(r))
                throw new Fault("DEGENERATE_CURVE", "Invalid curve radius or transform.");
            double maxAngle = Math.Min(Math.PI / 2, 4 * Math.Asin(Math.Sqrt(Math.Min(1, error / (2 * r)))));
            double n = Math.Ceiling(Math.Abs(sweep) / maxAngle);
            if (!(n >= 1) || n + points > 50000)
                throw Limit();
            return (int)n;
        }
        private void Walk(Entity e, Matrix3d m, string inherited, string prefix, int depth)
        {
            if (depth > 8 || ++objects > 10000)
                throw Limit();
            string source = e.Layer, layer = source == "0" ? inherited : source;
            string key = prefix + Hex(e.Handle);
            void Skip(string reason) => omissions.Add(new Obj { ["path"] = key, ["type"] = Snapshot.Kind(e), ["reason"] = reason });
            if (!e.Visible)
            {
                Skip("invisible");
                return;
            }
            if (e is DBText || e is MText || e is DBPoint || e is Dimension)
            {
                labels++;
                return;
            }
            if (e is Table || e.IsAProxy)
            {
                Skip("not_curve");
                return;
            }
            if (e is BlockReference block)
            {
                if (block.GetType() != typeof(BlockReference))
                {
                    Skip("specialized_insert");
                    return;
                }
                var btr = ctx.Read<BlockTableRecord>(block.BlockTableRecord);
                if (!block.ExtensionDictionary.IsNull &&
                   ctx.Read<DBDictionary>(block.ExtensionDictionary).Contains("ACAD_FILTER"))
                {
                    Skip("filtered_or_clipped_insert");
                    return;
                }
                if (btr.IsFromExternalReference || btr.IsFromOverlayReference || btr.IsUnloaded || btr.IsLayout || btr.IsDependent)
                {
                    Skip("external_or_layout");
                    return;
                }
                if (!stack.Add(btr.ObjectId))
                {
                    Skip("cyclic_block");
                    return;
                }
                try
                {
                    var next = m * block.BlockTransform;
                    foreach (ObjectId id in btr)
                        if (!id.IsNull && !id.IsErased)
                            Walk(ctx.Read<Entity>(id), next, layer, key + "/", depth + 1);
                }
                finally { stack.Remove(btr.ObjectId); }
                return;
            }
            var line = new List<double[]>();
            bool closed = false, sampled = false, hasWidth = false;
            void Add(Point3d p)
            {
                if (++points > 50000)
                    throw Limit();
                line.Add(XYZ(p.TransformBy(m)));
            }
            if (e is Line l)
            {
                Add(l.StartPoint);
                Add(l.EndPoint);
            }
            else if (e is Polyline pl)
            {
                int n = pl.NumberOfVertices;
                if (n < 2)
                {
                    Skip("degenerate_polyline");
                    return;
                }
                closed = pl.Closed;
                for (int i = 0; i < n; i++)
                {
                    hasWidth |= pl.GetStartWidthAt(i) != 0 || pl.GetEndWidthAt(i) != 0;
                    var a = pl.GetPoint3dAt(i);
                    Add(a);
                    if (!closed && i == n - 1)
                        break;
                    double bulge = pl.GetBulgeAt(i);
                    if (bulge == 0)
                        continue;
                    var b = pl.GetPoint3dAt((i + 1) % n);
                    double sweep = 4 * Math.Atan(Math.Abs(bulge));
                    double r = a.DistanceTo(b) * (1 + bulge * bulge) / (4 * Math.Abs(bulge));
                    int parts = Segments(r, sweep, m);
                    for (int j = 1; j < parts; j++)
                        Add(pl.GetPointAtParameter(i + (double)j / parts));
                    sampled = true;
                }
            }
            else if (e is Polyline2d legacy)
            {
                if (legacy.PolyType != Poly2dType.SimplePoly)
                {
                    Skip("fitted_polyline");
                    return;
                }
                closed = legacy.Closed;
                foreach (ObjectId id in legacy)
                {
                    var vertex = ctx.Read<Vertex2d>(id);
                    if (vertex.Bulge != 0)
                    {
                        Skip("legacy_arc_segment");
                        return;
                    }
                    hasWidth |= vertex.StartWidth != 0 || vertex.EndWidth != 0;
                    Add(legacy.VertexPosition(vertex));
                }
            }
            else if (e is Polyline3d spatial)
            {
                if (spatial.PolyType != Poly3dType.SimplePoly)
                {
                    Skip("fitted_polyline");
                    return;
                }
                closed = spatial.Closed;
                foreach (ObjectId id in spatial)
                    Add(ctx.Read<PolylineVertex3d>(id).Position);
            }
            else if (e is Circle || e is Arc || e is Ellipse)
            {
                var curve = (Curve)e;
                double from = curve.StartParam, to = curve.EndParam;
                if (to <= from)
                    to += 2 * Math.PI;
                double r = e is Circle circle ? circle.Radius : e is Arc arc ? arc.Radius : ((Ellipse)e).MajorRadius;
                int parts = Segments(r, to - from, m);
                closed = curve.Closed;
                for (int i = 0; i < parts; i++)
                    Add(curve.GetPointAtParameter(from + (to - from) * i / parts));
                if (!closed)
                    Add(curve.EndPoint);
                sampled = true;
            }
            else
            {
                Skip("unsupported_geometry");
                return;
            }
            if (line.Count < 2)
            {
                Skip("degenerate_path");
                return;
            }
            paths.Add(new Obj
            {
                ["path"] = key,
                ["type"] = Snapshot.Kind(e),
                ["source_layer"] = source,
                ["effective_layer"] = layer,
                ["closed"] = closed,
                ["sampled"] = sampled,
                ["has_width"] = hasWidth,
                ["vertices"] = line
            });
        }
    }
}

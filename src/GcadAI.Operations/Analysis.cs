// Adapted from AI-GCAD Bridge 0.8.0 for GcadAI 2026.
#nullable disable
using System;
using System.Linq;
using System.Collections.Generic;
using Gssoft.Gscad.DatabaseServices;
using Gssoft.Gscad.Geometry;
using static GcadAI.Operations.Coordinates;
using static GcadAI.Operations.DrawingContext;

namespace GcadAI.Operations
{
    internal static class Analysis
    {
        internal static bool Supported(Curve c) => c is Line || c is Arc || c is Circle || c is Ellipse || c is Polyline;
        internal static Point3d[] Intersections(Curve a, Curve b, Intersect mode)
        {
            using (var pts = new Point3dCollection())
            {
                a.IntersectWith(b, mode, pts, IntPtr.Zero, IntPtr.Zero);
                if (pts.Count > 10000)
                    throw Fault.Invalid("Too many intersections.");
                return pts.Cast<Point3d>().ToArray();
            }
        }
        internal static Obj Run(DrawingContext c, Obj p)
        {
            p.Only("document_id", "space", "analysis");
            var o = p.Map("analysis");
            var op = o.Str("op");
            var r = c.Envelope();
            r["op"] = op;
            if (op == "blocks")
            {
                o.Only("op", "name");
                var blocks = c.Read<BlockTable>(c.Db.BlockTableId);
                var rows = new List<Obj>();
                foreach (ObjectId id in blocks)
                {
                    var def = c.Read<BlockTableRecord>(id);
                    if (def.IsFromExternalReference || def.IsFromOverlayReference || def.IsLayout || def.IsAnonymous || def.IsDependent || o.Has("name") && !String.Equals(def.Name, o.Str("name"), StringComparison.OrdinalIgnoreCase))
                        continue;
                    if (rows.Count >= 4096)
                        throw Fault.Invalid("Filter block by name.");
                    rows.Add(new Obj
                    {
                        ["name"] = def.Name,
                        ["handle"] = Hex(def.Handle),
                        ["origin"] = XYZ(def.Origin),
                        ["dynamic"] = def.IsDynamicBlock,
                        ["xref"] = def.IsFromExternalReference || def.IsFromOverlayReference,
                        ["unloaded"] = def.IsUnloaded,
                        ["status"] = def.XrefStatus.ToString(),
                        ["attributes"] = def.HasAttributeDefinitions
                    });
                }
                r["blocks"] = rows;
            }
            else if (op == "intersect" || op == "clearance" || op == "collision")
            {
                o.Only("op", "a", "b", "threshold");
                var a = c.Find(HandleValue(o.Str("a"))) as Curve;
                var b = c.Find(HandleValue(o.Str("b"))) as Curve;
                if (!Supported(a) || !Supported(b) || a.ObjectId == b.ObjectId)
                    throw Fault.Invalid("Expected two distinct finite supported curves.");
                long Work(Curve curve) => curve is Polyline pl ? pl.NumberOfVertices : 1;
                if (Work(a) * Work(b) > 1000000)
                    throw Fault.Invalid("Pair too complex. Split or use the engineering client.");
                var points = Intersections(a, b, Intersect.OnBothOperands);
                r["points"] = points.Select(XYZ).ToArray();
                double threshold = o.Num("threshold", 0, 0, 1e10);
                if (op != "intersect")
                {
                    var pair = points.Length > 0 ? new[] { points[0], points[0] } : Closest(a, b);
                    double gap = pair[0].DistanceTo(pair[1]);
                    if (double.IsNaN(gap) || double.IsInfinity(gap))
                        throw Fault.Invalid("Indeterminate distance.");
                    r["distance"] = gap;
                    r["closest"] = pair.Select(XYZ).ToArray();
                    r["threshold"] = threshold;
                    r["collision"] = gap <= threshold + 1e-8;
                    r["basis"] = "curve_3d";
                }
            }
            else
                throw Fault.Invalid("Unknown analysis.");
            return r;
        }
        private static Point3d[] Closest(Curve a, Curve b)
        {
            using (var x = a.GetGeCurve())
            using (var y = b.GetGeCurve())
            {
                var points = x.GetClosestPointTo(y);
                try
                {
                    if (points == null || points.Length != 2)
                        throw Fault.Invalid("No closest pair.");
                    var pair = points.Select(v => v.Point).ToArray();
                    if (a.GetClosestPointTo(pair[0], false).DistanceTo(pair[0]) > 1e-6 || b.GetClosestPointTo(pair[1], false).DistanceTo(pair[1]) > 1e-6)
                        throw Fault.Invalid("Closest point outside bounded curves.");
                    return pair;
                }
                finally { if (points != null) foreach (var item in points) item?.Dispose(); }
            }
        }
    }
}

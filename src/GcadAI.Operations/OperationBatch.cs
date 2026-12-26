// Adapted from AI-GCAD Bridge 0.8.0 for GcadAI 2026.
#nullable disable
using System;
using System.Collections.Generic;
using System.Linq;
using Gssoft.Gscad.DatabaseServices;
using Gssoft.Gscad.Geometry;
using static GcadAI.Operations.DrawingContext;
using static GcadAI.Operations.Coordinates;

namespace GcadAI.Operations
{
    /// <summary>Typed plans. All targets are resolved before the first write, again inside the modal command.</summary>
    internal sealed partial class OperationBatch : IWriteBatch
    {
        private readonly List<Action> actions = new List<Action>();
        private readonly List<Func<DrawingContext, bool>> checks = new List<Func<DrawingContext, bool>>();
        private readonly List<string> created = new List<string>(), changed = new List<string>();
        private readonly Dictionary<long, string> pinned = new Dictionary<long, string>();
        private readonly HashSet<long> exclusive = new HashSet<long>();
        // No managed wrappers or ObjectIds belonging to an aborted transaction are
        // dereferenced in the verification transaction. Resolve stable handles afresh.
        private readonly List<long> registered = new List<long>();
        private readonly List<Obj> details = new List<Obj>();
        private readonly Obj counts = new Obj();
        private int budget;
        private readonly BlockBudget blockBudget = new();
        private long vertexBudget;
        public int AffectedCount { get; private set; }
        public int Count => details.Count;
        private void Reserve(int n)
        {
            budget = checked(budget + n);
            if (budget > 10000)
                throw Fault.Invalid("Split the batch at 10000 affected objects.");
        }
        private static void Require(bool condition, string message)
        {
            if (!condition)
                throw Fault.Invalid(message);
        }
        private static Point3d Pt(Obj o, string key) => Point(o.Get(key), key);
        private static bool Near(double a, double b) => Math.Abs(a - b) < 1e-7;
        private static void Distinct(Point3d a, Point3d b) => Require(a.DistanceTo(b) > 1e-7, "Coincident points.");
        private Entity Pin(DrawingContext c, Obj target, bool write = true)
        {
            target.Only("handle", "etag");
            long h = HandleValue(target.Str("handle"));
            var e = c.Find(h) ?? throw new Fault("NOT_FOUND", "Handle outside the selected space.");
            string tag = target.Str("etag", null, 64);
            if ((string)Snapshot.EntityData(c, e)["etag"] != tag)
                throw new Fault("STALE_ENTITY", "Entity fingerprint changed.");
            if (write)
            {
                c.WritableLayer(e.Layer);
                GuardAssociations(e);
                Require(!e.IsAProxy && !e.HasFields, "Proxy and field-backed objects are protected.");
                Require(e.Visible && !pinned.ContainsKey(h) && exclusive.Add(h), "Invisible or repeated target.");
            }
            else
                Require(!exclusive.Contains(h), "A source cannot also be a write target.");
            pinned[h] = tag;
            return e;
        }
        private Entity[] Targets(DrawingContext c, Obj o, bool write = true, int max = 10000)
        {
            var t = o.Objects("targets", 1, max);
            Require(t.Select(x => HandleValue(x.Str("handle"))).Distinct().Count() == t.Length, "Duplicate target.");
            Reserve(t.Length);
            return t.Select(x => Pin(c, x, write)).ToArray();
        }
        private static bool Simple(Entity e) => e is Line || e is Circle || e is Arc || e is Polyline || e is DBPoint ||
            e.GetType() == typeof(DBText) || e is MText || e is Ellipse;
        private static T Write<T>(DrawingContext c, T item) where T : DBObject =>
            (T)c.Tx.GetObject(item.ObjectId, OpenMode.ForWrite);
        private void Register(DrawingContext c, DBObject obj)
        {
            c.Tx.AddNewlyCreatedDBObject(obj, true);
            registered.Add(obj.Handle.Value);
        }
        private void Track(DrawingContext c, Entity e)
        {
            long h = e.Handle.Value;
            string type = Snapshot.Kind(e), layer = e.Layer;
            var bounds = Snapshot.Bounds(e);
            if (bounds != null && bounds.SelectMany(x => x).Any(x => double.IsNaN(x) || Math.Abs(x) > 1e12))
                throw Fault.Invalid("Geometry outside the supported coordinate range.");
            var sample = Snapshot.EntityData(c, e, false);
            checks.Add(ctx =>
            {
                var found = ctx.Find(h);
                return found != null && Snapshot.Kind(found) == type && found.Layer == layer &&
                    (Verification.Difference(sample, Snapshot.EntityData(ctx, found, false), 1e-6) == null);
            });
        }
        private void Append(DrawingContext c, Entity e)
        {
            try
            {
                c.WritableLayer(e.Layer);
                Write(c, c.Owner).AppendEntity(e);
                Register(c, e);
                created.Add(Hex(e.Handle));
                Track(c, e);
            }
            finally { if (e.ObjectId.IsNull) e.Dispose(); }
        }
        private void Changed(DrawingContext c, Entity e)
        {
            e.RecordGraphicsModified(true);
            changed.Add(Hex(e.Handle));
            Track(c, e);
            e.DowngradeOpen();
        }
        public OperationBatch(DrawingContext c, Obj p)
        {
            Require(p.Has("if_revision"), "Operations require if_revision from a fresh read.");
            var list = p.Objects("operations", 1, 256);
            var timer = System.Diagnostics.Stopwatch.StartNew();
            for (int index = 0; index < list.Length; index++)
            {
                if (timer.ElapsedMilliseconds > 20000)
                    throw new Fault("SCAN_LIMIT", "Use a smaller batch.");
                Obj o = list[index];
                string op = o.Str("op");
#if GCADAI_CONTROLLED
                if (op is "trim" or "extend")
                    throw new Fault("UNSUPPORTED_OPERATION", "受控读写版未开放修剪或延伸。");
#endif
                var info = new Obj { ["op"] = op };
                details.Add(info);
                counts[op] = ((int?)counts.Get(op) ?? 0) + 1;
                try
                {
                    switch (op)
                    {
                        case "copy":
                        case "rotate":
                        case "mirror":
                        case "scale":
                        case "array_rect":
                        case "array_polar":
                        case "offset":
                        case "move":
                            Transform(c, o, op);
                            break;
                        case "trim":
                        case "extend":
                            EditCurve(c, o, op);
                            AffectedCount += o.List("targets").Count;
                            break;
                        default:
                            throw Fault.Invalid("Unknown operation: " + op);
                    }
                    if (op == "offset")
                        info["distance"] = o.Num("distance");
                    if (o.Has("targets"))
                        info["targets"] = o.Objects("targets").Select(x => x.Str("handle")).ToArray();
                }
                catch (Fault ex) { ex.Details["index"] = index; throw; }
            }
        }
        public Obj Preview(DrawingContext c)
        {
            return new Obj
            {
                ["document_id"] = c.DocId,
                ["space"] = c.Space,
                ["dry_run"] = true,
                ["committed"] = false,
                ["count"] = Count,
                ["by_type"] = counts,
                ["operations"] = details,
                ["insunits"] = (int)c.Db.Insunits,
                ["object_budget"] = budget
            };
        }
        public void Apply(DrawingContext c)
        {
            var timer = System.Diagnostics.Stopwatch.StartNew();
            foreach (var action in actions)
            {
                if (timer.ElapsedMilliseconds > 30000)
                    throw new Fault("BATCH_LIMIT", "Split this operation into smaller batches.");
                action();
            }
            if (checks.Count == 0 || created.Count + changed.Count != AffectedCount)
                throw new Fault("VERIFY_FAILED", "No operation postcondition.");
        }
        public void Check(DrawingContext c)
        {
            for (int i = 0; i < checks.Count; i++)
                if (!checks[i](c))
                    throw new Fault("VERIFY_FAILED", "Operation readback failed at check " + i + ".");
        }
        public bool Restored(DrawingContext c)
        {
            return registered.All(h => h > 0 &&
                (!c.Db.TryGetObjectId(new Handle(h), out ObjectId id) || id.IsNull ||
                    !id.IsValid || id.IsErased || id.IsEffectivelyErased))
                && pinned.All(pair => c.Find(pair.Key) is Entity e && (string)Snapshot.EntityData(c, e)["etag"] == pair.Value);
        }
        public Obj Receipt(string token, string space, string plan)
        {
            return new Obj
            {
                ["document_id"] = token,
                ["space"] = space,
                ["plan_id"] = plan,
                ["dry_run"] = false,
                ["committed"] = true,
                ["saved_by_bridge"] = false,
                ["count"] = Count,
                ["by_type"] = counts,
                ["operations"] = details,
                ["handles"] = created.Concat(changed).ToArray(),
                ["created_handles"] = created.ToArray(),
                ["changed_handles"] = changed.ToArray(),
                ["deleted_handles"] = Array.Empty<string>()
            };
        }
    }
}

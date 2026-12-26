// Adapted from AI-GCAD Bridge 0.8.0 for GcadAI 2026.
#nullable disable
using System;
using System.Collections.Generic;
using System.Linq;
using Gssoft.Gscad.DatabaseServices;
using Gssoft.Gscad.Colors;

namespace GcadAI.Operations
{
    /// <summary>One batch owns one transaction. No writes occur while the plan is assembled.</summary>
    internal interface IWriteBatch
    {
        int Count
        {
            get;
        }
        int AffectedCount { get; }
        Obj Preview(DrawingContext c);
        void Apply(DrawingContext c);
        void Check(DrawingContext c);
        bool Restored(DrawingContext c);
        Obj Receipt(string token, string space, string plan);
    }

    internal sealed class Batch : IWriteBatch
    {
        private readonly Dictionary<string, int> layers = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        private readonly List<Mutation> changes = new List<Mutation>();
        private readonly Obj counts = new Obj();
        private readonly bool create;
        private readonly List<Obj> examples = new List<Obj>();
        public int Count => changes.Count;
        public int AffectedCount => Count;
        public Batch(DrawingContext c, Obj p, bool isCreate)
        {
            create = isCreate;
            if (p.Has("new_layers"))
            {
                foreach (Obj l in p.Objects("new_layers", 1, 64))
                {
                    l.Only("name", "color_index");
                    string name = l.Str("name", null, 255);
                    if (name != name.Trim() || name.Any(char.IsControl) || name.StartsWith("*", StringComparison.Ordinal) || name.Contains("|"))
                        throw Fault.Invalid("Invalid layer name.");
                    try
                    {
                        SymbolUtilityServices.ValidateSymbolName(name, false);
                    }
                    catch (Gssoft.Gscad.Runtime.Exception) { throw Fault.Invalid("Invalid layer name: " + name); }
                    if (layers.ContainsKey(name) || c.Layers.Has(name))
                        throw new Fault("LAYER_EXISTS", "new_layers must contain new unique names: " + name);
                    layers.Add(name, l.Int("color_index", 1, 255, 7));
                }
            }
            var seen = new HashSet<long>();
            var used = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var items = p.Objects(create ? "entities" : "updates", 1, create ? 50000 : 10000);
            int totalCells = 0, totalVertices = 0, totalAttributes = 0;
            var timer = System.Diagnostics.Stopwatch.StartNew();
            for (int i = 0; i < items.Length; i++)
            {
                try
                {
                    if (timer.ElapsedMilliseconds > 20000)
                        throw new Fault("SCAN_LIMIT", "Batch validation exceeded 20 seconds. Use a smaller batch.");
                    Mutation op = Writer.Prepare(c, items[i], create, layers);
                    totalCells += op.CellCount;
                    totalVertices += op.VertexCount;
                    totalAttributes += op.AttributeCount;
                    if (totalCells > 50000 || totalVertices > 250000 || totalAttributes > 100000)
                        throw new Fault("BATCH_LIMIT", "Batch exceeds 50000 native cells, 250000 polyline vertices or 100000 attributes.");
                    if (!create && !seen.Add(op.Handle))
                        throw Fault.Invalid("Multiple edits to one handle. Combine changes in set.");
                    if (op.Layer != null)
                        used.Add(op.Layer);
                    counts[op.Kind] = ((int?)counts.Get(op.Kind) ?? 0) + 1;
                    if ((op.Kind == "Hatch" || op.Kind == "Table") && (int)counts[op.Kind] > 128)
                        throw Fault.Invalid("One batch supports up to 128 tables or 128 hatches.");
                    if (examples.Count < 5 && !create)
                    {
                        var change = items[i].Map("set");
                        var summary = new Obj { ["handle"] = op.Handle.ToString("X"), ["keys"] = change.Keys.ToArray() };
                        if (change.Has("cells"))
                        {
                            var cells = change.List("cells", 1, 10000);
                            summary["cell_count"] = cells.Count;
                            summary["cell_sample"] = cells.Take(3).ToArray();
                        }
                        if (change.Has("attributes"))
                            summary["tags"] = change.Map("attributes").Keys.ToArray();
                        examples.Add(summary);
                    }
                    changes.Add(op);
                }
                catch (Fault e) { e.Details["index"] = i; throw; }
            }
            if (layers.Keys.Any(name => !used.Contains(name)))
                throw Fault.Invalid("Unused new layer.");
        }
        public Obj Preview(DrawingContext c)
        {
            Obj r = c.Envelope();
            r["dry_run"] = true;
            r["committed"] = false;
            r["count"] = Count;
            r["by_type"] = counts;
            r["new_layers"] = layers.Keys.ToArray();
            r["attribute_count"] = changes.Sum(x => x.AttributeCount);
            r["cell_count"] = changes.Sum(x => x.CellCount);
            r["insunits"] = (int)c.Db.Insunits;
            if (examples.Count > 0)
                r["updates"] = examples;
            r["sample"] = changes.Take(5).Select(op =>
            {
                var v = new Obj(op.Expected);
                Angles.Export(v);
                if (v.Has("vertices"))
                {
                    v["vertex_count"] = ((Array)v["vertices"]).Length;
                    v.Remove("vertices");
                    v.Remove("widths");
                    v.Remove("bulges");
                }
                if (!create)
                    v["handle"] = op.Handle.ToString("X");
                return v;
            }).ToArray();
            return r;
        }
        public bool Restored(DrawingContext c)
        {
            if (layers.Keys.Any(name => c.Layers.Has(name)))
                return false;
            foreach (var op in changes)
            {
                if (op.Handle == 0)
                    continue;
                var entity = c.Find(op.Handle);
                if (create)
                {
                    if (c.Db.TryGetObjectId(new Handle(op.Handle), out ObjectId id) && !id.IsNull && id.IsValid &&
                        !id.IsErased && !id.IsEffectivelyErased) return false;
                }
                else if (entity == null || (string)Snapshot.EntityData(c, entity)["etag"] != op.BeforeTag)
                    return false;
            }
            return true;
        }
        public void Apply(DrawingContext c)
        {
            if (layers.Count != 0)
            {
                var table = (LayerTable)c.Tx.GetObject(c.Layers.ObjectId, OpenMode.ForWrite);
                foreach (var pair in layers)
                {
                    var l = new LayerTableRecord();
                    bool registered = false;
                    try
                    {
                        l.Name = pair.Key;
                        l.Color = Color.FromColorIndex(ColorMethod.ByAci, (short)pair.Value);
                        table.Add(l);
                        c.Tx.AddNewlyCreatedDBObject(l, true);
                        registered = true;
                        c.LayerCache.Add(pair.Key, l);
                    }
                    finally { if (!registered) l.Dispose(); }
                }
            }
            if (create)
                c.Tx.GetObject(c.Owner.ObjectId, OpenMode.ForWrite);
            for (int i = 0; i < changes.Count; i++)
            {
                try
                {
                    changes[i].Apply(c);
                }
                catch (Fault e) { e.Details["index"] = i; throw; }
                catch (Gssoft.Gscad.Runtime.Exception e) { throw new Fault("CAD_WRITE_ERROR", e.Message, new Obj { ["index"] = i }); }
            }
        }
        public void Check(DrawingContext c)
        {
            foreach (var kv in layers)
                if (c.WritableLayer(kv.Key).Color.ColorIndex != kv.Value)
                    throw new Fault("VERIFY_FAILED", "New layer color mismatch.");
            for (int i = 0; i < changes.Count; i++)
            {
                try
                {
                    changes[i].Check(c);
                }
                catch (Fault e) { e.Details["index"] = i; throw; }
                catch (Gssoft.Gscad.Runtime.Exception e) { throw new Fault("VERIFY_FAILED", e.Message, new Obj { ["index"] = i }); }
            }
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
                ["replayed"] = false,
                ["current_snapshot"] = true,
                ["saved_by_bridge"] = false,
                ["count"] = Count,
                ["by_type"] = counts,
                ["new_layers"] = layers.Keys.ToArray(),
                ["handles"] = changes.Select(o => o.Handle.ToString("X")).ToArray()
            };
        }
    }
}

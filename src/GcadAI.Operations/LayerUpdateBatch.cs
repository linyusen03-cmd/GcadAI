using System.Text.Json;
using Gssoft.Gscad.ApplicationServices;
using Gssoft.Gscad.Colors;
using Gssoft.Gscad.DatabaseServices;
using static GcadAI.Operations.DrawingContext;

namespace GcadAI.Operations;

// Layer changes are global across spaces. Proof includes the complete layer table
// and a conservative graph of every resident object potentially affected.
internal sealed class LayerUpdateBatch : IPreparedWrite
{
    private readonly DrawingContext source;
    private readonly Obj[] requests;
    private readonly string[] names;
    private readonly Obj[] changes;
    private readonly State original, expected;
    private bool started, applied, checkedBeforeCommit, verified;
    public int AffectedCount => requests.Length;

    private sealed record State(Obj Layers, Obj Impact)
    {
        internal string Digest() => new Obj { ["layers"] = Layers, ["impact"] = Impact }.Digest();
    }

    internal LayerUpdateBatch(DrawingContext c, Obj args)
    {
        source = c;
        requests = args.Objects("layer_updates", 1, 64);
        names = requests.Select(r => r.Str("name")).ToArray();
        original = Capture(c, names);
        var proposed = new Obj(original.Layers);
        changes = requests.Select(row =>
        {
            string name = row.Str("name");
            Obj set = row.Map("set");
            if (set.Has("lineweight") && !Enum.IsDefined((LineWeight)set.Int("lineweight", -3, 211)))
                throw Fault.Invalid("Use a standard native layer lineweight in hundredths of a millimeter.");
            if (set.Has("linetype")) set["linetype"] = LineType(c, set.Str("linetype")).Name;
            var actual = original.Layers.Map(name);
            var after = LayerChanges.Expect(actual, row);
            proposed[name] = after;
            return new Obj { ["handle"] = actual["handle"], ["name"] = name, ["before"] = actual, ["after"] = after };
        }).ToArray();
        expected = new State(proposed, original.Impact);
    }

    private static LinetypeTableRecord LineType(DrawingContext c, string name)
    {
        var table = c.Read<LinetypeTable>(c.Db.LinetypeTableId);
        if (!table.Has(name)) throw new Fault("UNKNOWN_LINETYPE", "Linetype must already be loaded: " + name);
        var record = c.Read<LinetypeTableRecord>(table[name]);
        if (record.IsDependent || record.ObjectId == c.Db.ByBlockLinetype || record.ObjectId == c.Db.ByLayerLinetype)
            throw Fault.Invalid("Expected a local, explicit layer linetype.");
        return record;
    }

    private static State Capture(DrawingContext c, string[] names)
    {
        var layers = new Obj();
        foreach (ObjectId id in c.Layers)
        {
            if (id.IsNull || id.IsErased) continue;
            var layer = c.Read<LayerTableRecord>(id);
            var row = DescribeLayer(layer);
            row["current"] = id == c.Db.Clayer;
            row["linetype"] = c.Read<LinetypeTableRecord>(layer.LinetypeObjectId).Name;
            layers.Add(layer.Name, row);
        }
        foreach (string name in names)
        {
            if (!layers.Has(name)) throw new Fault("STALE_LAYER", "Missing layer or changed spelling: " + name);
            LayerChanges.Guard(layers.Map(name));
        }
        return new State(layers, Scope(c, names));
    }

    private static Obj Scope(DrawingContext c, string[] names)
    {
        var targets = names.ToDictionary(name => c.Layer(name).ObjectId, name => name);
        var direct = names.ToDictionary(name => name, _ => new List<Entity>());
        var users = new Dictionary<ObjectId, List<BlockReference>>();
        var owners = new Dictionary<ObjectId, BlockTableRecord>();
        int scanned = 0;
        void Index(Entity e)
        {
            if (++scanned > 100000) throw new Fault("SCAN_LIMIT", "Layer impact scan exceeded 100000 objects.");
            if (e.IsAProxy) throw new Fault("INCOMPLETE_IMPACT", "Cannot verify a proxy's layer dependencies.");
            if (targets.TryGetValue(e.LayerId, out var name)) direct[name].Add(e);
        }
        // Include off, hidden, frozen and invisible objects. Do not use graphical selection.
        foreach (ObjectId id in c.Read<BlockTable>(c.Db.BlockTableId))
        {
            if (id.IsNull || id.IsErased) continue;
            var owner = c.Read<BlockTableRecord>(id);
            if (owner.IsFromExternalReference || owner.IsFromOverlayReference || owner.IsUnloaded || owner.IsDependent)
                throw new Fault("INCOMPLETE_IMPACT", "External or unloaded block dependencies are not supported.");
            owners.Add(id, owner);
            foreach (ObjectId item in owner)
            {
                if (item.IsNull || item.IsErased) continue;
                var e = c.Read<Entity>(item);
                Index(e);
                if (e is not BlockReference block) continue;
                if (!users.TryGetValue(block.BlockTableRecord, out var list)) users.Add(block.BlockTableRecord, list = []);
                list.Add(block);
                if (block is Table) continue;
                foreach (ObjectId attr in block.AttributeCollection)
                    if (!attr.IsNull && !attr.IsErased) Index(c.Read<AttributeReference>(attr));
            }
        }

        var result = new Obj();
        var details = new Obj();
        int total = 0;
        foreach (var (name, items) in direct)
        {
            var affected = new SortedSet<string>(StringComparer.Ordinal);
            var expanded = new HashSet<ObjectId>();
            var visited = new HashSet<ObjectId>();
            var upward = new Queue<ObjectId>();
            var downward = new Queue<BlockReference>();
            void Include(Entity e)
            {
                var handle = Hex(e.Handle);
                if (!affected.Add(handle)) return;
                if (++total > 4096) throw new Fault("BATCH_LIMIT", "More than 4096 layer/object impacts.");
                if (details.Has(handle)) return;
                var owner = e is AttributeReference ? c.Read<BlockReference>(e.OwnerId).OwnerId : e.OwnerId;
                if (!owners.TryGetValue(owner, out var record))
                    throw new Fault("INCOMPLETE_IMPACT", "Unresolved layer object owner.");
                details[handle] = new Obj
                {
                    ["type"] = Snapshot.Kind(e),
                    ["owner"] = Hex(e.OwnerId.Handle),
                    ["layer"] = e.Layer,
                    ["space_or_definition"] = record.IsLayout ? c.Read<Layout>(record.LayoutId).LayoutName : record.Name,
                    ["visible"] = e.Visible,
                    ["etag"] = Snapshot.EntityData(c, e)["etag"]
                };
            }
            foreach (var item in items)
            {
                Include(item);
                if (item is AttributeReference)
                {
                    var parent = c.Read<BlockReference>(item.OwnerId);
                    Include(parent);
                    upward.Enqueue(parent.OwnerId);
                }
                else upward.Enqueue(item.OwnerId);
                if (item is BlockReference reference) downward.Enqueue(reference);
            }
            // A reference on the target layer can hide or restyle its entire subtree.
            while (downward.TryDequeue(out var block))
            {
                BlockReader.GuardReference(c, block);
                foreach (ObjectId id in block.AttributeCollection)
                    if (!id.IsNull && !id.IsErased) Include(c.Read<AttributeReference>(id));
                if (!expanded.Add(block.BlockTableRecord)) continue;
                if (!owners.TryGetValue(block.BlockTableRecord, out var def))
                    throw new Fault("INCOMPLETE_IMPACT", "Missing referenced definition.");
                Writer.GuardDefinition(def);
                foreach (ObjectId id in def)
                {
                    if (id.IsNull || id.IsErased) continue;
                    var child = c.Read<Entity>(id);
                    Include(child);
                    if (child is BlockReference next) downward.Enqueue(next);
                }
            }
            // A definition member on this layer affects each of its parent insertions.
            while (upward.TryDequeue(out var owner))
            {
                if (!visited.Add(owner)) continue;
                if (!owners.TryGetValue(owner, out var def))
                    throw new Fault("INCOMPLETE_IMPACT", "Missing owner definition.");
                if (def.IsLayout) continue;
                Writer.GuardDefinition(def);
                var linked = users.GetValueOrDefault(owner) ?? [];
                using var native = def.GetBlockReferenceIds(true, false);
                if (native.Count != linked.Count || !linked.Select(x => x.ObjectId).ToHashSet().SetEquals(native.Cast<ObjectId>()))
                    throw new Fault("INCOMPLETE_IMPACT", "Layer reference index differs from the native user list.");
                foreach (var parent in linked)
                {
                    BlockReader.GuardReference(c, parent);
                    Include(parent);
                    upward.Enqueue(parent.OwnerId);
                }
            }
            result[name] = new Obj
            {
                ["direct"] = items.Select(e => Hex(e.Handle)).Order(StringComparer.Ordinal).ToArray(),
                ["direct_count"] = items.Count,
                ["affected"] = affected.ToArray(),
                ["affected_count"] = affected.Count
            };
        }
        return new Obj { ["by_layer"] = result, ["objects"] = details, ["count"] = details.Count };
    }

    public JsonElement Preview()
    {
        if (started) throw Fault.Invalid("Layer batch already started.");
        var result = Result();
        // Entity.Visible describes the object alone. Preserve the individual layer
        // flags as well, including the states of indirectly affected layers.
        var visibility = new Obj();
        var objectLayers = original.Impact.Map("objects").Values.Cast<Obj>().Select(e => e.Str("layer"));
        foreach (string name in names.Concat(objectLayers).Distinct(StringComparer.Ordinal))
        {
            var row = original.Layers.Map(name);
            visibility[name] = new Obj
            {
                ["off"] = row["off"],
                ["hidden"] = row["hidden"],
                ["frozen"] = row["frozen"],
                ["off_after"] = expected.Layers.Map(name)["off"]
            };
        }
        result["impact"] = new Obj(original.Impact) { ["visibility"] = visibility };
        result["before_etag"] = original.Digest();
        result["dry_run"] = true;
        result["committed"] = false;
        return Json.Export(result);
    }

    public void Apply()
    {
        if (started || source.Tx.IsDisposed || !source.Matches(source.Doc) || source.Doc.IsReadOnly)
            throw Fault.Invalid("Invalid layer transaction or document.");
        started = true;
        if (Capture(source, names).Digest() != original.Digest())
            throw new Fault("STALE_LAYER", "Layer state or scope changed after preparation.");
        foreach (var request in requests)
        {
            var id = source.Layer(request.Str("name")).ObjectId;
            var layer = (LayerTableRecord)source.Tx.GetObject(id, OpenMode.ForWrite);
            var set = request.Map("set");
            if (set.Has("color_index"))
                layer.Color = Color.FromColorIndex(ColorMethod.ByAci, (short)set.Int("color_index", 1, 255));
            if (set.Has("linetype")) layer.LinetypeObjectId = LineType(source, set.Str("linetype")).ObjectId;
            if (set.Has("lineweight")) layer.LineWeight = (LineWeight)set.Int("lineweight", -3, 211);
            if (set.Has("plottable")) layer.IsPlottable = set.Bool("plottable");
            if (set.Has("off")) layer.IsOff = set.Bool("off");
            layer.DowngradeOpen();
        }
        applied = true;
    }

    private State Current(Document doc, Transaction tx)
    {
        if (!source.Matches(doc)) throw new Fault("WRONG_DOCUMENT", "Layer target changed.");
        return Capture(new DrawingContext(doc, tx, source.Envelope()), names);
    }

    public void Check(Document doc, Transaction tx)
    {
        verified = false;
        if (!applied) throw Fault.Invalid("Layer apply has not completed.");
        var actual = Current(doc, tx);
        if (actual.Digest() != expected.Digest())
        {
            var field = Verification.Difference(expected.Layers, actual.Layers, 0) ?? "impact";
            throw new Fault("VERIFY_FAILED", "Layer or scope mismatch: " + field);
        }
        if (ReferenceEquals(tx, source.Tx)) checkedBeforeCommit = true;
        else if (!checkedBeforeCommit) throw new Fault("VERIFY_FAILED", "Missing layer precommit evidence.");
        else verified = true;
    }

    public bool Restored(Document doc, Transaction tx) => Current(doc, tx).Digest() == original.Digest();

    public IChangeProof DetachProof()
    {
        if (!checkedBeforeCommit) throw Fault.Invalid("Precommit layer verification required.");
        return new LayerProof(source.Envelope(), names.ToArray(), original.Digest(), expected.Digest());
    }

    private Obj Result() => new()
    {
        ["document_id"] = source.DocId,
        ["space"] = source.Space,
        ["count"] = AffectedCount,
        ["affected_count"] = AffectedCount,
        ["layers"] = changes,
        ["layer_handles"] = requests.Select(r => r.Str("handle")).ToArray(),
        ["handles"] = Array.Empty<string>(),
        ["impact_count"] = original.Impact["count"]
    };

    public JsonElement Receipt(string planId)
    {
        if (!verified) throw Fault.Invalid("Independent layer readback required.");
        var result = Result();
        result["plan_id"] = planId;
        result["committed"] = true;
        result["dry_run"] = false;
        result["before_etag"] = original.Digest();
        result["after_etag"] = expected.Digest();
        return Json.Export(result);
    }

    private sealed record LayerProof(Obj Binding, string[] Names, string Before, string After) : IChangeProof
    {
        public bool Unchanged(Document doc, Transaction tx) =>
            Capture(new DrawingContext(doc, tx, Binding), Names).Digest() == After;
        public bool Restored(Document doc, Transaction tx) =>
            Capture(new DrawingContext(doc, tx, Binding), Names).Digest() == Before;
    }
}

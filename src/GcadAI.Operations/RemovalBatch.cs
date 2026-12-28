#if GCADAI_CONTROLLED || GCADAI_ERASE_TEST
using System.Text.Json;
using Gssoft.Gscad.ApplicationServices;
using Gssoft.Gscad.DatabaseServices;
using static GcadAI.Operations.DrawingContext;

namespace GcadAI.Operations;

// Destructive work has a separate method and a one-use approval on its whole preview.
// Related label edits and replacement geometry are prepared before anything is erased.
internal sealed class RemovalBatch : IPreparedWrite
{
    private readonly DrawingContext original;
    private readonly SortedDictionary<long, string> targets = new();
    private readonly List<IPreparedWrite> parts = [];
    private readonly JsonElement preview;
    private readonly int initialCount, additions;
    private bool started, applied, verified;
    private Evidence? proof;
    public int AffectedCount => targets.Count + parts.Sum(p => p.AffectedCount);

    internal RemovalBatch(Document doc, Transaction tx, JsonElement args)
    {
        var p = Json.Import(args);
        p.Only("document_id", "space", "if_revision", "expected_insunits", "mode", "confirm_count",
            "targets", "updates", "entities");
        original = new DrawingContext(doc, tx, p);
        if (p.Str("mode") != "erase_entities" || original.Space != "Model" || doc.IsReadOnly ||
            original.Db.IsPartiallyOpened || original.Db.CurrentSpaceId != original.Owner.ObjectId ||
            p.Int("expected_insunits", 1, 255) != (int)original.Db.Insunits)
            throw new Fault("SCOPE_DENIED", "Expected a fully opened writable model with matching units.");
        var rows = new List<Obj>();
        foreach (var item in p.Objects("targets", 1, 1000))
        {
            item.Only("handle", "etag");
            long h = HandleValue(item.Str("handle"));
            if (!targets.TryAdd(h, item.Str("etag", null, 64))) throw Fault.Invalid("Duplicate removal target.");
            var snapshot = VerifyTarget(h);
            Angles.Export(snapshot);
            rows.Add(snapshot);
        }
        if (targets.Count != p.Int("confirm_count", 1, 1000)) throw Fault.Invalid("Removal count mismatch.");
        initialCount = CountModel(original);
        if (p.Has("updates"))
        {
            foreach (var item in p.Objects("updates", 1, 1000))
            {
                if (targets.ContainsKey(HandleValue(item.Str("handle"))))
                    throw Fault.Invalid("Cannot edit and remove the same object.");
                if (item.Map("set").Has("style_from")) throw Fault.Invalid("Use explicit local styles.");
            }
            parts.Add(Prepare("updates", WriteArguments.Update));
        }
        if (p.Has("entities"))
        {
            var items = p.Objects("entities", 1, 1000);
            additions = items.Length;
            foreach (var item in items)
                if (item.Str("type") is not ("Line" or "Circle" or "Arc" or "Polyline" or "Rectangle" or "Text" or "MText")
                    || item.Has("style_from"))
                    throw Fault.Invalid("Only independent replacement marks, text and borders are allowed.");
            parts.Add(Prepare("entities", WriteArguments.Create));
        }
        if (AffectedCount > 1000) throw new Fault("BATCH_LIMIT", "Maximum 1000 affected items in one removal plan.");
        var report = original.Envelope();
        report["mode"] = "erase_entities";
        report["targets"] = rows;
        report["confirm_count"] = targets.Count;
        report["affected_count"] = AffectedCount;
        report["model_count_before"] = initialCount;
        report["model_count_after"] = initialCount - targets.Count + additions;
        report["dry_run"] = true;
        report["committed"] = false;
        report["changes"] = parts.Select(part => part.Preview()).ToArray();
        if (p.Has("updates")) report["updates"] = p["updates"];
        if (p.Has("entities")) report["entities"] = p["entities"];
        preview = Json.Export(report);

        IPreparedWrite Prepare(string key, string method)
        {
            var payload = original.Envelope();
            payload["if_revision"] = p["if_revision"];
            payload["expected_insunits"] = p["expected_insunits"];
            payload[key] = p[key];
            return Engine.Prepare(doc, tx, method, Json.Export(payload));
        }
    }

    private Obj VerifyTarget(long h)
    {
        var e = original.Find(h) ?? throw new Fault("NOT_FOUND", $"Missing model-space target: {h:X}");
        using var data = e.XData;
        if (!(e is Line or Circle or Arc or Polyline or DBPoint or MText or AlignedDimension or RotatedDimension ||
              e.GetType() == typeof(DBText) || e.GetType() == typeof(BlockReference)) ||
            e.IsAProxy || !e.Visible || e.HasFields || !e.ExtensionDictionary.IsNull || data != null)
            throw new Fault("PROTECTED_OBJECT", $"Complex, hidden, annotated or linked object: {h:X}");
        if (e is BlockReference block)
        {
            var definition = original.Read<BlockTableRecord>(block.BlockTableRecord);
            if (block.IsDynamicBlock || definition.IsDependent || definition.IsFromExternalReference ||
                definition.IsFromOverlayReference || definition.IsAnonymous || block.AttributeCollection.Count != 0)
                throw new Fault("PROTECTED_BLOCK", "Only independent static references without attributes may be removed.");
        }
        GuardAssociations(e);
        original.WritableLayer(e.Layer);
        var snapshot = Snapshot.EntityData(original, e);
        if (snapshot.Str("etag") != targets[h]) throw new Fault("STALE_ENTITY", $"Target changed: {h:X}");
        return snapshot;
    }

    private static int CountModel(DrawingContext c)
    {
        int count = 0;
        foreach (ObjectId id in c.Owner)
            if (!id.IsNull && !id.IsErased && ++count > 250000)
                throw new Fault("SCAN_LIMIT", "Removal verification exceeds 250000 resident objects.");
        return count;
    }

    public JsonElement Preview() => !started ? preview : throw Fault.Invalid("Spent removal plan.");

    public void Apply()
    {
        if (started || original.Tx.IsDisposed || !original.Matches(original.Doc))
            throw Fault.Invalid("Removal plan is stale.");
        started = true;
        foreach (var h in targets.Keys)
        {
            VerifyTarget(h);
            var entity = original.Find(h)!;
            var writable = (Entity)original.Tx.GetObject(entity.ObjectId, OpenMode.ForWrite);
            writable.Erase(true);
            if (!writable.IsErased) throw new Fault("VERIFY_FAILED", "Target still present.");
#if GCADAI_ERASE_TEST
            // Compiled only into the process-bound test binary. Reached only after
            // matching the complete fixed A fixture, never in a controlled build.
            if (targets.Count == 2 && h == targets.First().Key)
                throw new Fault("TEST_ABORT_AFTER_ERASE", $"Injected after erasing {h:X}, before the second target.");
#endif
        }
        foreach (var part in parts) part.Apply();
        applied = true;
    }

    public void Check(Document doc, Transaction tx)
    {
        if (!applied || !original.Matches(doc)) throw Fault.Invalid("Incorrect removal transaction.");
        foreach (var part in parts) part.Check(doc, tx);
        if (ReferenceEquals(original.Tx, tx))
            proof = new Evidence(original.Envelope(), new(targets), initialCount, additions,
                parts.Select(s => s.DetachProof()).ToArray());
        if (proof == null || !proof.Unchanged(doc, tx))
            throw new Fault("VERIFY_FAILED", "Unexpected surviving target, replacement or model count.");
        verified = original.Tx.IsDisposed && !ReferenceEquals(original.Tx, tx);
    }

    public bool Restored(Document doc, Transaction tx) => original.Matches(doc) &&
        RestoredTargets(new DrawingContext(doc, tx, original.Envelope()), targets, initialCount) &&
        parts.All(part => part.Restored(doc, tx));

    public IChangeProof DetachProof() => proof ?? throw Fault.Invalid("Missing removal proof.");

    public JsonElement Receipt(string planId)
    {
        if (!verified) throw Fault.Invalid("Missing independent verification.");
        var result = original.Envelope();
        result["mode"] = "erase_entities";
        result["plan_id"] = planId;
        result["committed"] = true;
        result["dry_run"] = false;
        result["deleted"] = targets.Count;
        result["handles"] = targets.Keys.Select(h => h.ToString("X")).ToArray();
        result["affected_count"] = AffectedCount;
        result["changes"] = parts.Select(s => s.Receipt(planId)).ToArray();
        result["model_count_after"] = initialCount - targets.Count + additions;
        return Json.Export(result);
    }

    private static bool RestoredTargets(DrawingContext c, SortedDictionary<long, string> tags, int total) =>
        CountModel(c) == total && tags.All(p => c.Find(p.Key) is Entity e && Snapshot.EntityData(c, e).Str("etag") == p.Value);

    private sealed record Evidence(Obj Binding, SortedDictionary<long, string> Targets, int Initial, int Added,
        IChangeProof[] Parts) : IChangeProof
    {
        public bool Unchanged(Document doc, Transaction tx)
        {
            var c = new DrawingContext(doc, tx, Binding);
            if (CountModel(c) != Initial - Targets.Count + Added) return false;
            foreach (long h in Targets.Keys)
                if (c.Find(h) != null || (c.Db.TryGetObjectId(new Handle(h), out var id)
                    && (id.IsNull || !id.IsValid || !id.IsErased))) return false;
            return Parts.All(proof => proof.Unchanged(doc, tx));
        }

        public bool Restored(Document doc, Transaction tx) =>
            RestoredTargets(new DrawingContext(doc, tx, Binding), Targets, Initial) &&
            Parts.All(proof => proof.Restored(doc, tx));
    }
}
#endif

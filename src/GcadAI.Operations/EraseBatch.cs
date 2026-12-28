#if GCADAI_ERASE_TEST
using System.Text.Json;
using Gssoft.Gscad.DatabaseServices;
using Document = Gssoft.Gscad.ApplicationServices.Document;
using App = Gssoft.Gscad.ApplicationServices.Core.Application;
using static GcadAI.Operations.DrawingContext;

namespace GcadAI.Operations;

// The caller must independently authorize this test run, bind the exact A copy,
// check if_revision and re-create this plan inside the command's transaction.
internal sealed class EraseBatch : IPreparedWrite
{
    private const string MarkerLayer = "M2_ERASE_TEST";
    private const int MaxTargets = 32;
    private const int MaxModel = 128;
    private readonly DrawingContext context;
    private readonly Proof proof;
    private readonly JsonElement preview;
    private readonly Dictionary<long, string> expected;
    private bool started, applied, checkedBeforeCommit, verified;

    private EraseBatch(DrawingContext c, Proof evidence, Obj report, Dictionary<long, Obj> selected)
    {
        context = c;
        proof = evidence;
        preview = Json.Export(report);
        expected = selected.ToDictionary(pair => pair.Key, pair => pair.Value.Str("etag"));
    }

    internal static IPreparedWrite Prepare(Document doc, Transaction tx, JsonElement args)
    {
        var p = Json.Import(args);
        p.Only("document_id", "space", "expected_insunits", "if_revision", "targets", "confirm_count", "mode", "abort_after_first");
        if (p.Str("space") != "Model" || p.Str("mode") != "erase_markers" ||
            p.Get("if_revision") is not long revision || revision < 0)
            throw Fault.Invalid("Require model space, erase_markers and a nonnegative source revision.");
        int units = p.Int("expected_insunits", 4, 4);
        var targets = p.Objects("targets", 1, MaxTargets);
        if (targets.Length != p.Int("confirm_count", 1, MaxTargets))
            throw Fault.Invalid("Confirmed count must exactly match the target list.");

        var c = new DrawingContext(doc, tx, p);
        string path = FixturePath();
        var baseline = Capture(c, path);
        var selected = new Dictionary<long, Obj>();
        foreach (var item in targets)
        {
            item.Only("handle", "etag");
            long h = HandleValue(item.Str("handle"));
            if (!baseline.Rows.TryGetValue(h, out var row) || row.Str("type") != nameof(Circle) ||
                row.Str("layer") != MarkerLayer)
                throw new Fault("PROTECTED_MARKER", "Expected a top-level test marker circle.");
            if (row.Str("etag") != item.Str("etag", null, 64))
                throw new Fault("STALE_OBJECT", "Marker changed: " + h.ToString("X"));
            if (!selected.TryAdd(h, row)) throw Fault.Invalid("Duplicate target handle.");
        }

        long[] handles = selected.Keys.ToArray();
        if (p.Bool("abort_after_first"))
        {
            if (handles.Length != 2 || baseline.Rows.Count != 3 || selected.Values.Any(x => x.Num("radius") != 25))
                throw Fault.Invalid("Fault injection requires the two known circles in the sole test model.");
            p.Remove("abort_after_first");
            p["mode"] = "erase_entities";
            return new RemovalBatch(doc, tx, Json.Export(p));
        }
        var survivors = baseline.Rows.Where(pair => !selected.ContainsKey(pair.Key)).Select(pair => pair.Value);
        var evidence = new Proof(path, c.DocId, handles, baseline.LayerTag, baseline.Rows.Count,
            Digest(baseline.Rows.Values), Digest(survivors));
        var report = c.Envelope();
        report["mode"] = "erase_markers";
        report["insunits"] = units;
        report["if_revision"] = revision;
        report["dry_run"] = true;
        report["committed"] = false;
        report["count"] = report["confirm_count"] = report["affected_count"] = handles.Length;
        report["model_count_before"] = baseline.Rows.Count;
        report["model_count_after"] = baseline.Rows.Count - handles.Length;
        report["layer_etag"] = baseline.LayerTag;
        report["model_etag"] = evidence.Before;
        report["non_target_etag"] = evidence.Remaining;
        report["targets"] = selected.Values.ToArray();
        return new EraseBatch(c, evidence, report, selected);
    }

    private static string FixturePath()
    {
        var lab = new FileInfo(typeof(EraseBatch).Assembly.Location).Directory;
        if (lab?.Name != "lab" || lab.Parent?.Parent?.Name != "m2" || lab.Parent.Parent.Parent?.Name != "sandbox")
            throw new Fault("WRONG_FIXTURE", "Marker removal requires an isolated Lab build.");
        return Path.Combine(lab.Parent.FullName, "A", "同名测试.dwg");
    }

    private static void GuardDocument(DrawingContext c, string path)
    {
        if (!c.Matches(c.Doc) || c.Doc.IsReadOnly || !c.Doc.IsActive ||
            !ReferenceEquals(c.Doc, App.DocumentManager.MdiActiveDocument) ||
            !string.Equals(c.Doc.Name, path, StringComparison.OrdinalIgnoreCase) ||
            !string.Equals(c.Db.Filename, path, StringComparison.OrdinalIgnoreCase) ||
            c.Db.IsPartiallyOpened || !c.Db.TileMode || c.Db.Insunits != UnitsValue.Millimeters ||
            c.Owner.ObjectId != SymbolUtilityServices.GetBlockModelSpaceId(c.Db) ||
            c.Db.CurrentSpaceId != c.Owner.ObjectId || c.Db.TransactionManager.NumberOfActiveTransactions != 1 ||
            c.Owner.IsFromExternalReference || c.Owner.IsFromOverlayReference || c.Owner.IsDependent)
            throw new Fault("WRONG_FIXTURE", "Expected the active, writable A model in one transaction.");
    }

    private static Obj Inspect(DrawingContext c, Entity entity)
    {
        using var data = entity.XData;
        // Only simple independent circles and lines can be collateral witnesses.
        if ((entity.GetType() != typeof(Circle) && entity.GetType() != typeof(Line)) ||
            entity.OwnerId != c.Owner.ObjectId || entity.IsAProxy || !entity.Visible || entity.HasFields ||
            data != null || !entity.ExtensionDictionary.IsNull || entity.IsErased || entity.ObjectId.IsEffectivelyErased)
            throw new Fault("PROTECTED_OBJECT", "Complex, associated or non-model object in the test fixture.");
        GuardAssociations(entity);
        return Snapshot.EntityData(c, entity);
    }

    private static (SortedDictionary<long, Obj> Rows, string LayerTag) Capture(DrawingContext c, string path)
    {
        GuardDocument(c, path);
        var layer = c.WritableLayer(MarkerLayer);
        var layerData = DescribeLayer(layer);
        layerData["linetype"] = c.Read<LinetypeTableRecord>(layer.LinetypeObjectId).Name;
        var rows = new SortedDictionary<long, Obj>();
        foreach (ObjectId id in c.Owner)
        {
            if (id.IsErased) continue;
            if (rows.Count >= MaxModel) throw new Fault("BATCH_LIMIT", "Marker test model exceeds 128 entities.");
            var entity = c.Read<Entity>(id);
            var row = Inspect(c, entity);
            if (entity.Layer == MarkerLayer && entity.LayerId != layer.ObjectId)
                throw new Fault("PROTECTED_LAYER", "Unexpected marker layer identity.");
            rows.Add(entity.Handle.Value, row);
        }
        return (rows, layerData.Digest());
    }

    private static string Digest(IEnumerable<Obj> rows) => new Obj { ["model"] = rows.ToArray() }.Digest();

    public int AffectedCount => proof.Handles.Length;
    public JsonElement Preview() => !started ? preview : throw Fault.Invalid("Spent marker plan.");

    public void Apply()
    {
        if (started || context.Tx.IsDisposed) throw Fault.Invalid("Spent marker plan.");
        started = true;
        if (!proof.Restored(context.Doc, context.Tx)) throw new Fault("STALE_PLAN", "Marker baseline changed.");
        foreach (long handle in proof.Handles)
        {
            GuardDocument(context, proof.Path);
            var entity = context.Find(handle);
            if (entity?.GetType() != typeof(Circle) || entity.Layer != MarkerLayer ||
                entity.LayerId != context.WritableLayer(MarkerLayer).ObjectId ||
                Inspect(context, entity).Str("etag") != expected[handle])
                throw new Fault("STALE_OBJECT", "Marker no longer available.");
            var marker = (Circle)context.Tx.GetObject(entity.ObjectId, OpenMode.ForWrite);
            marker.Erase(true);
            if (!marker.IsErased) throw new Fault("VERIFY_FAILED", "Marker was not erased.");
        }
        applied = true;
    }

    public void Check(Document doc, Transaction tx)
    {
        verified = false;
        if (!applied || !context.Matches(doc) || !proof.Unchanged(doc, tx))
            throw new Fault("VERIFY_FAILED", "Deleted handles, model count or surviving objects differ.");
        if (ReferenceEquals(tx, context.Tx)) checkedBeforeCommit = true;
        else if (checkedBeforeCommit && context.Tx.IsDisposed) verified = true;
        else throw Fault.Invalid("Require precommit check followed by an independent read.");
    }

    public bool Restored(Document doc, Transaction tx) => context.Matches(doc) && proof.Restored(doc, tx);

    public IChangeProof DetachProof() => checkedBeforeCommit ? proof :
        throw Fault.Invalid("Missing precommit proof.");

    public JsonElement Receipt(string planId)
    {
        if (!verified) throw Fault.Invalid("Independent verification required.");
        return Json.Export(new Obj
        {
            ["document_id"] = proof.DocumentId, ["space"] = "Model", ["plan_id"] = planId,
            ["mode"] = "erase_markers", ["dry_run"] = false, ["committed"] = true,
            ["count"] = AffectedCount, ["affected_count"] = AffectedCount, ["deleted"] = AffectedCount,
            ["handles"] = proof.Handles.Select(h => h.ToString("X")).ToArray(),
            ["model_count_before"] = proof.Total, ["model_count_after"] = proof.Total - AffectedCount,
            ["non_target_etag"] = proof.Remaining
        });
    }

    // No live CAD objects. The host's undo guard independently checks session, document
    // instance, activation lease, source request, revision and uninterrupted command history.
    private sealed record Proof(string Path, string DocumentId, long[] Handles, string LayerTag,
                                int Total, string Before, string Remaining) : IChangeProof
    {
        private DrawingContext Bind(Document doc, Transaction tx) =>
            new(doc, tx, new Obj { ["document_id"] = DocumentId, ["space"] = "Model" });

        public bool Unchanged(Document doc, Transaction tx)
        {
            var c = Bind(doc, tx);
            var snapshot = Capture(c, Path);
            if (snapshot.LayerTag != LayerTag || snapshot.Rows.Count != Total - Handles.Length ||
                Digest(snapshot.Rows.Values) != Remaining) return false;
            foreach (long h in Handles)
            {
                if (snapshot.Rows.ContainsKey(h)) return false;
                if (c.Db.TryGetObjectId(new Handle(h), out var id) &&
                    (id.IsNull || !id.IsValid || !id.IsErased)) return false;
            }
            return true;
        }

        public bool Restored(Document doc, Transaction tx)
        {
            var snapshot = Capture(Bind(doc, tx), Path);
            return snapshot.LayerTag == LayerTag && snapshot.Rows.Count == Total &&
                   Digest(snapshot.Rows.Values) == Before && Handles.All(snapshot.Rows.ContainsKey);
        }
    }
}
#endif

using System.Text.Json;
using Gssoft.Gscad.ApplicationServices;
using Gssoft.Gscad.DatabaseServices;

namespace GcadAI.Operations;

internal static class Engine
{
    internal static JsonElement Read(Document doc, Transaction tx, string method, JsonElement args)
    {
        var p = Json.Import(args);
        var c = new DrawingContext(doc, tx, p);
        Obj result = method switch
        {
            "get_selection" => SelectionReader.Implied(c, p),
            "read_block" => BlockReader.Read(c, p),
            "get_layers" => c.LayerList(p),
            "query_entities" when p.Has("analysis") => Analysis.Run(c, p),
            "query_entities" => Queries.Query(c, p),
            "verify_entities" => Verification.Verify(c, p),
            "catalog" => ReadCatalog(c, p),
            _ => throw new Fault("METHOD_NOT_FOUND", "Unknown read method.")
        };
        if (method == "get_layers")
            foreach (var row in (List<Obj>)result["layers"]) row["description"] ??= "";
        result["document_id"] = c.DocId;
        result["space"] = c.Space;
        result["insunits"] = (int)c.Db.Insunits;
        return Json.Export(result);
    }

    private static Obj ReadCatalog(DrawingContext c, Obj p)
    {
        p.Only("document_id", "space");
        return Catalog.Read(c.Db, c.Tx);
    }

    internal static IPreparedWrite Prepare(Document doc, Transaction tx, string method, JsonElement args)
    {
        var p = WriteArguments.Parse(method, args);
        var c = new DrawingContext(doc, tx, p);
        if (doc.IsReadOnly) throw new Fault("READ_ONLY", "Drawing is read-only.");
        if ((int)c.Db.Insunits != p.Int("expected_insunits", 1, 255))
            throw new Fault("UNIT_MISMATCH", "Check drawing units before preparing this batch.");
        if (method == LayerChanges.Method) return new LayerUpdateBatch(c, p);
        IWriteBatch batch = method == "isolate_block" ? new IsolationBatch(c, p) :
            method == "create_layers_batch" ? new LayerBatch(c, p) :
            p.Has("operations") ? new OperationBatch(c, p) : new Batch(c, p, method == WriteArguments.Create);
        return new PreparedBatch(c, batch, p);
    }
}

// Never store this object in a plan or replay cache. Only UndoProof is detached.
internal sealed class PreparedBatch : IPreparedWrite
{
    private readonly DrawingContext original;
    private readonly IWriteBatch batch;
    private readonly Obj binding;
    private readonly Dictionary<long, string> before = [];
    private bool started, applied, verified;
    private UndoProof? proof;
    public int AffectedCount => batch.AffectedCount;

    internal PreparedBatch(DrawingContext c, IWriteBatch batch, Obj args)
    {
        original = c;
        this.batch = batch;
        binding = c.Envelope();
        void Pin(Obj target) => before[DrawingContext.HandleValue(target.Str("handle"))] = target.Str("etag");
        if (batch is IsolationBatch isolated)
            before.Add(isolated.Original.Root, isolated.Original.RootTag);
        else if (args.Has("updates"))
            foreach (var item in args.Objects("updates")) Pin(item);
        foreach (var source in c.StyleSources)
            if (!before.TryAdd(source.Key, source.Value)) throw Fault.Invalid("Style samples must be independent of write targets.");
        if (args.Has("operations"))
            foreach (var op in args.Objects("operations"))
            {
                foreach (var target in op.Objects("targets")) Pin(target);
                if (op.Has("boundary")) Pin(op.Map("boundary"));
            }
        if (args.Has("entities"))
            foreach (var item in args.Objects("entities"))
            {
                if (item.Has("boundary_handle"))
                    before[DrawingContext.HandleValue(item.Str("boundary_handle"))] = item.Str("boundary_etag");
                if (item.Has("holes")) foreach (var hole in item.Objects("holes")) Pin(hole);
            }
    }

    private DrawingContext Bind(Document doc, Transaction tx)
    {
        if (!original.Matches(doc))
            throw new Fault("WRONG_DOCUMENT", "Use the original document and database.");
        return new DrawingContext(doc, tx, binding);
    }

    public JsonElement Preview()
    {
        if (started) throw Fault.Invalid("Cannot preview a spent batch.");
        Obj result = batch.Preview(original);
        if (original.StyleSources.Count != 0)
            result["style_sources"] = original.StyleSources.Keys.Select(h => h.ToString("X")).ToArray();
        result["affected_count"] = AffectedCount;
        return Json.Export(result);
    }

    public void Apply()
    {
        if (started || original.Tx.IsDisposed) throw Fault.Invalid("Batch is spent or the preparation transaction ended.");
        if (!original.Matches(original.Doc)) throw new Fault("WRONG_DOCUMENT", "Database changed before mutation.");
        started = true;
        batch.Apply(original);
        applied = true;
    }

    public void Check(Document doc, Transaction tx)
    {
        if (!applied) throw Fault.Invalid("Apply did not finish.");
        verified = false;
        var c = Bind(doc, tx);
        batch.Check(c);
        if (ReferenceEquals(original.Tx, tx))
        {
            proof = new UndoProof(c, before, batch.Receipt(c.DocId, c.Space, ""), AffectedCount, (batch as IsolationBatch)?.Evidence);
            return;
        }
        if (proof == null) throw new Fault("VERIFY_FAILED", "Missing precommit evidence.");
        proof.CheckCurrent(c);
        verified = true;
    }

    public bool Restored(Document doc, Transaction tx)
    {
        var c = Bind(doc, tx);
        return batch.Restored(c) && before.All(p => c.Find(p.Key) is Entity e && (string)Snapshot.EntityData(c, e)["etag"] == p.Value);
    }
    public IChangeProof DetachProof() => CaptureProof();
    public UndoProof CaptureProof() => proof ?? throw Fault.Invalid("Precommit check required.");
    public JsonElement Receipt(string planId)
    {
        if (!verified) throw Fault.Invalid("Independent readback required.");
        var result = batch.Receipt(original.DocId, original.Space, planId);
        result["affected_count"] = AffectedCount;
        return Json.Export(result);
    }
}

// No Document, ObjectId, transaction or live CAD wrapper escapes into the undo cache.
// The host must check identity, activation, revision and non-target changes separately.
internal sealed class UndoProof : IChangeProof
{
    private readonly Obj binding;
    private readonly Dictionary<long, string> before, after;
    private readonly Dictionary<string, string> layers;
    private readonly Dictionary<long, Obj> dimensionFields = [];
    private readonly Dictionary<long, string> autoPosition = [];
    private readonly long[] layerHandles;
    private readonly IsolationProof? isolation;

    internal UndoProof(DrawingContext c, Dictionary<long, string> before, Obj receipt, int affected, IsolationProof? isolation)
    {
        this.isolation = isolation;
        binding = c.Envelope();
        this.before = new(before);
        after = new(before);
        var handles = ((string[])receipt["handles"]).Select(DrawingContext.HandleValue).ToHashSet();
        int count = receipt.Get("layer_handles") is string[] symbols ? symbols.Length : handles.Count;
        if (count != affected) throw new Fault("VERIFY_FAILED", "Wrong affected entity count.");
        foreach (long h in handles)
        {
            var e = c.Find(h) ?? throw new Fault("VERIFY_FAILED", "Missing affected entity.");
            var row = Snapshot.EntityData(c, e);
            after[h] = (string)row["etag"];
            if (e is Dimension && dimensionFields.Count < 32) dimensionFields.Add(h, row);
            if (!before.ContainsKey(h) && e is RadialDimension or DiametricDimension or Point3AngularDimension)
                autoPosition[h] = AutoLayoutDigest(row);
        }
        foreach (var pair in before)
            if (!handles.Contains(pair.Key) && Tag(c, pair.Key) != pair.Value)
                throw new Fault("VERIFY_FAILED", "Read-only source changed.");
        layers = (receipt.Get("new_layers") as string[] ?? []).ToDictionary(x => x, x => LayerTag(c, x));
        layerHandles = layers.Keys.Select(name => c.Layer(name).Handle.Value).ToArray();
    }

    private static string? Tag(DrawingContext c, long h) =>
        c.Find(h) is Entity e ? (string)Snapshot.EntityData(c, e)["etag"] : null;
    private static string AutoLayoutDigest(Obj row)
    {
        var copy = new Obj(row);
        copy.Remove("text_position");
        copy.Remove("etag");
        return copy.Digest();
    }
    private static string LayerTag(DrawingContext c, string name)
    {
        var layer = c.Layer(name);
        var data = DrawingContext.DescribeLayer(layer);
        data["linetype"] = c.Read<LinetypeTableRecord>(layer.LinetypeObjectId).Name;
        return data.Digest();
    }

    public bool Unchanged(Document doc, Transaction tx)
    {
        var c = new DrawingContext(doc, tx, binding);
        return (isolation == null || isolation.Unchanged(c)) && after.All(p => Tag(c, p.Key) == p.Value) &&
            layers.All(p => c.Layers.Has(p.Key) && LayerTag(c, p.Key) == p.Value);
    }

    internal void CheckCurrent(DrawingContext c)
    {
        if (isolation != null && !isolation.Unchanged(c))
            throw new Fault("VERIFY_FAILED", "The isolated block path changed after commit.");
        var finalized = new Dictionary<long, string>();
        foreach (var pair in after)
        {
            var e = c.Find(pair.Key) ?? throw new Fault("VERIFY_FAILED", $"Handle {pair.Key:X} absent after commit.");
            var current = Snapshot.EntityData(c, e);
            if ((string)current["etag"] == pair.Value) continue;
            // GstarCAD positions text while closing a new radius, diameter or angle
            // dimension. No explicit position is accepted on these three paths.
            if (autoPosition.TryGetValue(pair.Key, out var expectedLayout) &&
                current.Get("text_position") is double[] point && point.Length == 3 &&
                point.All(x => double.IsFinite(x) && Math.Abs(x) <= 1e12) &&
                AutoLayoutDigest(current) == expectedLayout)
            {
                finalized[pair.Key] = (string)current["etag"];
                continue;
            }
            var field = "etag";
            if (dimensionFields.TryGetValue(pair.Key, out var expected))
                field = Verification.Difference(expected, current, 0) ?? field;
            throw new Fault("VERIFY_FAILED", $"Independent readback differs at {pair.Key:X} ({field}).");
        }
        foreach (var pair in finalized) after[pair.Key] = pair.Value;
        autoPosition.Clear();
        if (layers.Any(p => !c.Layers.Has(p.Key) || LayerTag(c, p.Key) != p.Value))
            throw new Fault("VERIFY_FAILED", "The created layer changed after commit.");
    }

    public bool Restored(Document doc, Transaction tx)
    {
        var c = new DrawingContext(doc, tx, binding);
        return (isolation == null || isolation.Restored(c)) && layers.Keys.All(name => !c.Layers.Has(name)) && layerHandles.All(h => !LayerBatch.Exists(c, h)) &&
            before.All(p => Tag(c, p.Key) == p.Value) &&
            after.Keys.Where(h => !before.ContainsKey(h)).All(h =>
                !c.Db.TryGetObjectId(new Handle(h), out ObjectId id) || id.IsNull || !id.IsValid || id.IsErased || id.IsEffectivelyErased);
    }
}

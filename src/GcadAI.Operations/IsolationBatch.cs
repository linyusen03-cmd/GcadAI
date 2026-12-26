using Gssoft.Gscad.DatabaseServices;
using static GcadAI.Operations.DrawingContext;

namespace GcadAI.Operations;

// One selected outer reference, one nested path. No writes to existing definitions.
internal sealed class IsolationBatch : IWriteBatch
{
    private readonly BlockPath path;
    private readonly string[] names;
    private readonly Obj[] edits;
    private readonly long[] newPath;
    private readonly string rootSignature;
    private readonly Obj sample;
    private readonly Dictionary<long, long> copies = [];
    private readonly List<long> created = [];
    private readonly Dictionary<long, string> untouchedCopies = [];
    private Batch? modified;
    internal BlockImpact Original { get; }
    internal IsolationProof? Evidence { get; private set; }
    public int Count => edits.Length;
    public int AffectedCount => 1;

    internal IsolationBatch(DrawingContext c, Obj p)
    {
        path = new BlockPath(c, p.Words("path", 8).Select(HandleValue));
        names = p.Words("new_names", 8);
        var blocks = c.Read<BlockTable>(c.Db.BlockTableId);
        foreach (var name in names)
            if (blocks.Has(LayerBatch.ValidateName(name))) throw new Fault("BLOCK_EXISTS", name);
        Original = new BlockImpact(c, path);
        if (Original.Digest != p.Str("impact_etag", null, 64))
            throw new Fault("STALE_IMPACT", "Block members or reference scope changed.");
        var root = path.References[0];
        Guard(c, root);
        rootSignature = Signature(c, root, true, false);
        newPath = new long[names.Length];
        newPath[0] = Original.Root;
        var copiedBlocks = new BlockBudget();
        copiedBlocks.Include(1, root.AttributeCollection.Count);
        foreach (var def in path.Definitions)
        {
            Writer.GuardTree(c, def);
            using var data = def.XData;
            if (data != null || !def.ExtensionDictionary.IsNull)
                throw new Fault("PROTECTED_BLOCK", "Definition metadata requires a separate review.");
            foreach (ObjectId id in def)
            {
                if (id.IsNull || id.IsErased) continue;
                var member = c.Read<Entity>(id);
                if (member is BlockReference nested) copiedBlocks.Include(1, nested.AttributeCollection.Count);
                Guard(c, member);
            }
        }
        edits = p.Objects("updates", 1, 1000);
        var local = new DrawingContext(c, path.Definitions[^1]);
        // Validate the intended mutations without modifying the originals.
        var preview = new Batch(local, p, false);
        sample = preview.Preview(local);
    }

    private static void Guard(DrawingContext c, Entity e)
    {
        using var data = e.XData;
        if (data != null || e.HasFields || !e.ExtensionDictionary.IsNull || e.IsAProxy ||
            Snapshot.Kind(e) is not ("Line" or "Circle" or "Point" or "Arc" or "Polyline" or "Text" or "MText" or
                "AlignedDimension" or "RotatedDimension" or "BlockReference" or "AttributeDefinition"))
            throw new Fault("PROTECTED_BLOCK", "Complex member or attached data: " + Hex(e.Handle));
        GuardAssociations(e);
        c.WritableLayer(e.Layer);
        if (e is AttributeDefinition ad && ad.IsMTextAttributeDefinition) throw Fault.Invalid("Multiline definition.");
        if (e is not BlockReference b) return;
        BlockReader.GuardReference(c, b);
        if (!b.Visible) throw Fault.Invalid("Invisible reference.");
        foreach (ObjectId id in b.AttributeCollection)
        {
            var attr = c.Read<AttributeReference>(id);
            using var xdata = attr.XData;
            if (attr.IsMTextAttribute || attr.HasFields || !attr.ExtensionDictionary.IsNull || xdata != null)
                throw new Fault("PROTECTED_ATTRIBUTE", "Complex attribute.");
            c.WritableLayer(attr.Layer);
            GuardAssociations(attr);
        }
    }

    private static string Signature(DrawingContext c, Entity e, bool relink, bool clone)
    {
        var state = Snapshot.EntityData(c, e, false);
        if (relink) { state.Remove("name"); state.Remove("definition"); }
        if (clone)
        {
            state.Remove("handle");
            if (state.Get("attributes") is List<Obj> attrs)
                foreach (var attr in attrs) attr.Remove("handle");
        }
        return state.Digest();
    }

    public void Apply(DrawingContext c)
    {
        var table = (BlockTable)c.Tx.GetObject(c.Db.BlockTableId, OpenMode.ForWrite);
        var dest = new BlockTableRecord[names.Length];
        for (int i = names.Length - 1; i >= 0; i--)
        {
            var source = path.Definitions[i];
            var block = new BlockTableRecord();
            try
            {
                block.Name = names[i];
                block.Origin = source.Origin;
                block.Units = source.Units;
                block.BlockScaling = source.BlockScaling;
                block.Explodable = source.Explodable;
                block.Comments = source.Comments;
                table.Add(block);
                c.Tx.AddNewlyCreatedDBObject(block, true);
            }
            finally { if (block.ObjectId.IsNull) block.Dispose(); }
            created.Add(block.Handle.Value);
            dest[i] = block;
            if (!block.Origin.IsEqualTo(source.Origin) || block.Units != source.Units || block.BlockScaling != source.BlockScaling ||
                block.Explodable != source.Explodable || block.Comments != source.Comments)
                throw new Fault("VERIFY_FAILED", "Definition metadata differs.");
            var members = source.Cast<ObjectId>().Where(id => !id.IsNull && !id.IsErased).ToArray();
            using var ids = new ObjectIdCollection(members);
            using var mapping = new IdMapping();
            c.Db.DeepCloneObjects(ids, block.ObjectId, mapping, false);
            if (block.Cast<ObjectId>().Count(id => !id.IsNull && !id.IsErased) != members.Length)
                throw new Fault("VERIFY_FAILED", "Member count changed during cloning.");
            var edited = edits.Select(x => HandleValue(x.Str("handle"))).ToHashSet();
            foreach (var id in members)
            {
                var mapped = mapping[id];
                if (!mapped.IsCloned || mapped.Value == id) throw new Fault("VERIFY_FAILED", "Missing independent clone.");
                var copy = c.Read<Entity>(mapped.Value);
                if (copy.OwnerId != block.ObjectId) throw new Fault("VERIFY_FAILED", "Invalid clone ownership.");
                copies.Add(id.Handle.Value, copy.Handle.Value);
                created.Add(copy.Handle.Value);
                var original = c.Read<Entity>(id);
                bool relink = i + 1 < names.Length && id == path.References[i + 1].ObjectId;
                if (relink)
                {
                    Bind(c, (BlockReference)copy, dest[i + 1]);
                    newPath[i + 1] = copy.Handle.Value;
                }
                if (Signature(c, original, relink, true) != Signature(c, copy, relink, true))
                    throw new Fault("VERIFY_FAILED", "Cloning changed member geometry or attributes.");
                if (!edited.Contains(id.Handle.Value))
                    untouchedCopies.Add(copy.Handle.Value, (string)Snapshot.EntityData(c, copy)["etag"]);
                if (copy is BlockReference insert)
                    foreach (ObjectId attrId in insert.AttributeCollection)
                    {
                        var attr = c.Read<AttributeReference>(attrId);
                        if (attr.OwnerId != insert.ObjectId) throw new Fault("VERIFY_FAILED", "Attribute was not cloned independently.");
                        created.Add(attr.Handle.Value);
                    }
            }
        }
        var local = new DrawingContext(c, dest[^1]);
        var targets = new List<object>();
        foreach (var edit in edits)
        {
            long h = copies[HandleValue(edit.Str("handle"))];
            var copy = local.Find(h) ?? throw new Fault("VERIFY_FAILED", "Cloned member is missing.");
            targets.Add(new Obj { ["handle"] = Hex(copy.Handle), ["etag"] = Snapshot.EntityData(local, copy)["etag"], ["set"] = edit.Map("set") });
        }
        modified = new Batch(local, new Obj { ["updates"] = targets }, false);
        modified.Apply(local);
        Bind(c, path.References[0], dest[0]);
    }

    private static void Bind(DrawingContext c, BlockReference reference, BlockTableRecord target)
    {
        var block = (BlockReference)c.Tx.GetObject(reference.ObjectId, OpenMode.ForWrite);
        block.BlockTableRecord = target.ObjectId;
        block.RecordGraphicsModified(true);
        block.DowngradeOpen();
    }

    public void Check(DrawingContext c)
    {
        var resolved = new BlockPath(c, newPath);
        if (modified == null || !resolved.Definitions.Select(d => d.Name).SequenceEqual(names) ||
            rootSignature != Signature(c, resolved.References[0], true, false) || !Original.Matches(c, true))
            throw new Fault("VERIFY_FAILED", "Reference scope, transform, attributes or original definition changed.");
        foreach (var pair in untouchedCopies)
            if (!c.Db.TryGetObjectId(new Handle(pair.Key), out var id) || id.IsErased ||
                (string)Snapshot.EntityData(c, c.Read<Entity>(id))["etag"] != pair.Value)
                throw new Fault("VERIFY_FAILED", "Unselected cloned member changed.");
        modified.Check(new DrawingContext(c, resolved.Definitions[^1]));
        var after = new BlockImpact(c, resolved);
        if ((int)after.Summary["direct_count"] != 1 || (int)after.Summary["indirect_count"] != names.Length - 1)
            throw new Fault("VERIFY_FAILED", "New definition has unexpected users.");
        Evidence ??= new IsolationProof(Original, after, names, created.ToArray(), newPath);
    }

    public bool Restored(DrawingContext c) => IsolationProof.Restored(c, Original, names, created);

    public Obj Preview(DrawingContext c)
    {
        var result = new Obj(sample)
        {
            ["impact"] = Original.Summary,
            ["impact_etag"] = Original.Digest,
            ["new_names"] = names,
            ["copy_member_count"] = path.Definitions.Sum(d => d.Cast<ObjectId>().Count(id => !id.IsNull && !id.IsErased)),
            ["mode"] = "isolate_instance"
        };
        return result;
    }

    public Obj Receipt(string token, string space, string plan) => new()
    {
        ["document_id"] = token,
        ["space"] = space,
        ["plan_id"] = plan,
        ["dry_run"] = false,
        ["committed"] = true,
        ["count"] = Count,
        ["handles"] = new[] { Original.Root.ToString("X") },
        ["new_names"] = names,
        ["new_path"] = newPath.Select(h => h.ToString("X")).ToArray(),
        ["member_map"] = edits.ToDictionary(e => e.Str("handle"), e => copies[HandleValue(e.Str("handle"))].ToString("X"))
    };
}

internal sealed record IsolationProof(BlockImpact Original, BlockImpact After, string[] Names, long[] Created, long[] Path)
{
    internal bool Unchanged(DrawingContext c) => Original.Matches(c, true) &&
        new BlockImpact(c, new BlockPath(c, Path)).Digest == After.Digest;

    internal bool Restored(DrawingContext c) => Restored(c, Original, Names, Created);

    internal static bool Restored(DrawingContext c, BlockImpact original, string[] names, IEnumerable<long> created)
    {
        var blocks = c.Read<BlockTable>(c.Db.BlockTableId);
        return !names.Any(blocks.Has) && !created.Any(h => LayerBatch.Exists(c, h)) &&
            original.Matches(c, false) && new BlockImpact(c,
                new BlockPath(c, ((string[])original.Summary["path"]).Select(HandleValue))).Digest == original.Digest;
    }
}

using Gssoft.Gscad.DatabaseServices;
using static GcadAI.Operations.DrawingContext;

namespace GcadAI.Operations;

internal sealed class BlockPath
{
    internal readonly List<BlockReference> References = [];
    internal readonly List<BlockTableRecord> Definitions = [];

    internal BlockPath(DrawingContext c, IEnumerable<long> handles)
    {
        var owner = c.Owner;
        var visited = new HashSet<ObjectId>();
        foreach (long handle in handles)
        {
            if (!c.Db.TryGetObjectId(new Handle(handle), out var id) || id.IsNull || !id.IsValid ||
                id.IsErased || id.IsEffectivelyErased || c.Tx.GetObject(id, OpenMode.ForRead) is not BlockReference block ||
                block.OwnerId != owner.ObjectId)
                throw new Fault("NOT_FOUND", "Reference does not belong to this path.");
            BlockReader.GuardReference(c, block);
            owner = c.Read<BlockTableRecord>(block.BlockTableRecord);
            Writer.GuardDefinition(owner);
            if (!visited.Add(owner.ObjectId)) throw Fault.Invalid("Cyclic block path.");
            Definitions.Add(owner);
            References.Add(block);
        }
    }
}

// Detached, handle-based evidence. Count unique resident references, not the number
// of rendered occurrences when a shared ancestor has several top-level inserts.
internal sealed class BlockImpact
{
    private readonly Dictionary<long, string> definitions = [], references = [];
    internal Obj Summary { get; }
    internal string Digest { get; }
    internal long Root { get; }
    internal string RootTag => references[Root];

    internal BlockImpact(DrawingContext c, BlockPath path)
    {
        Root = path.References[0].Handle.Value;
        var leaf = path.Definitions[^1];
        var queue = new Queue<BlockTableRecord>();
        queue.Enqueue(leaf);
        var direct = new List<Obj>();
        var indirect = new List<Obj>();
        int memberCount = 0;
        while (queue.TryDequeue(out var definition))
        {
            if (definitions.ContainsKey(definition.Handle.Value)) continue;
            if (definitions.Count >= 512) throw new Fault("BATCH_LIMIT", "More than 512 related definitions.");
            Writer.GuardDefinition(definition);
            definitions.Add(definition.Handle.Value, DefinitionTag(c, definition, ref memberCount));
            using var ids = definition.GetBlockReferenceIds(true, false);
            if (ids.Count + references.Count > 10000) throw new Fault("BATCH_LIMIT", "More than 10000 related references.");
            foreach (var id in ids.Cast<ObjectId>().OrderBy(id => id.Handle.Value))
            {
                var block = c.Read<BlockReference>(id);
                BlockReader.GuardReference(c, block);
                if (block.BlockTableRecord != definition.ObjectId)
                    throw new Fault("INCOMPLETE_IMPACT", "Reference graph is inconsistent.");
                var owner = c.Read<BlockTableRecord>(block.OwnerId);
                var tag = (string)Snapshot.EntityData(c, block)["etag"];
                references.Add(block.Handle.Value, tag);
                (definition.ObjectId == leaf.ObjectId ? direct : indirect).Add(new Obj
                {
                    ["handle"] = Hex(block.Handle),
                    ["owner"] = Hex(owner.Handle),
                    ["definition"] = Hex(definition.Handle),
                    ["etag"] = tag,
                    ["space"] = owner.IsLayout ? c.Read<Layout>(owner.LayoutId).LayoutName : null!
                });
                if (!owner.IsLayout) queue.Enqueue(owner);
            }
        }
        if (path.References.Any(b => !references.ContainsKey(b.Handle.Value)))
            throw new Fault("INCOMPLETE_IMPACT", "Reference graph does not include the entire path.");
        Summary = new Obj
        {
            ["path"] = path.References.Select(b => Hex(b.Handle)).ToArray(),
            ["definitions"] = definitions.Select(p => new Obj { ["handle"] = p.Key.ToString("X"), ["etag"] = p.Value }).ToArray(),
            ["direct"] = direct,
            ["indirect"] = indirect,
            ["direct_count"] = direct.Count,
            ["indirect_count"] = indirect.Count,
            ["member_count"] = memberCount
        };
        Digest = Summary.Digest();
    }

    private static string DefinitionTag(DrawingContext c, BlockTableRecord def, ref int count)
    {
        var tags = new List<string>();
        foreach (ObjectId id in def)
        {
            if (id.IsNull || id.IsErased) continue;
            if (++count > 10000) throw new Fault("BATCH_LIMIT", "More than 10000 related members.");
            tags.Add((string)Snapshot.EntityData(c, c.Read<Entity>(id))["etag"]);
        }
        return new Obj
        {
            ["name"] = def.Name,
            ["comments"] = def.Comments,
            ["origin"] = Coordinates.XYZ(def.Origin),
            ["units"] = (int)def.Units,
            ["scale"] = (int)def.BlockScaling,
            ["explodable"] = def.Explodable,
            ["members"] = tags
        }.Digest();
    }

    internal bool Matches(DrawingContext c, bool ignoreRoot)
    {
        int count = 0;
        foreach (var pair in definitions)
            if (!c.Db.TryGetObjectId(new Handle(pair.Key), out var id) || id.IsErased ||
                DefinitionTag(c, c.Read<BlockTableRecord>(id), ref count) != pair.Value) return false;
        foreach (var pair in references)
        {
            if (ignoreRoot && pair.Key == Root) continue;
            if (!c.Db.TryGetObjectId(new Handle(pair.Key), out var id) || id.IsErased ||
                (string)Snapshot.EntityData(c, c.Read<BlockReference>(id))["etag"] != pair.Value) return false;
        }
        return true;
    }
}

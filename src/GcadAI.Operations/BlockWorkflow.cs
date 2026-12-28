#if GCADAI_CONTROLLED
using System.Text.Json;
using Gssoft.Gscad.ApplicationServices;
using Gssoft.Gscad.DatabaseServices;
using Gssoft.Gscad.Geometry;
using static GcadAI.Operations.DrawingContext;
using static GcadAI.Operations.Coordinates;

namespace GcadAI.Operations;

internal static class BlockObjects
{
    internal static Entity[] Targets(DrawingContext c, Obj p, int limit = 1000)
    {
        var seen = new HashSet<long>();
        return p.Objects("targets", 1, limit).Select(item =>
        {
            item.Only("handle", "etag");
            long id = HandleValue(item.Str("handle"));
            if (!seen.Add(id)) throw Fault.Invalid("重复的对象句柄。");
            var e = c.Find(id) ?? throw new Fault("NOT_FOUND", "对象不在当前模型中。");
            if (Snapshot.EntityData(c, e).Str("etag") != item.Str("etag"))
                throw new Fault("STALE_ENTITY", "选定对象已变化。");
            return e;
        }).ToArray();
    }

    internal static void Guard(Entity e, bool attribute = false)
    {
        if (e.GetType() != typeof(DBText) && e is not (Line or Polyline or Circle or Arc or Ellipse or Solid or MText)
            && !(attribute && e is AttributeDefinition { IsMTextAttributeDefinition: false }))
            throw new Fault("UNSUPPORTED_ENTITY", "仅支持普通线、轻量多段线、圆、弧、椭圆、二维实填面及文字。");
        Plain(e);
    }

    internal static void Plain(Entity e)
    {
        using var xdata = e.XData;
        if (e.IsAProxy || e.HasFields || !e.ExtensionDictionary.IsNull || xdata != null)
            throw new Fault("PROTECTED_OBJECT", "不处理代理、参数组成员、字段、扩展数据或扩展字典。");
        GuardAssociations(e);
    }

    internal static Entity[] Members(DrawingContext c, BlockTableRecord def)
    {
        Writer.GuardDefinition(def);
        using var data = def.XData;
        if (data != null || !def.ExtensionDictionary.IsNull)
            throw new Fault("PROTECTED_BLOCK", "块定义包含额外元数据。");
        var rows = new List<Entity>();
        foreach (ObjectId id in def)
        {
            if (id.IsNull || id.IsErased) continue;
            if (rows.Count >= 10000) throw new Fault("BATCH_LIMIT", "定义超过一万个成员。");
            var e = c.Read<Entity>(id);
            Guard(e, true);
            rows.Add(e);
        }
        if (rows.Count == 0) throw Fault.Invalid("不接受空定义。");
        return rows.ToArray();
    }

    internal static Obj Portable(DrawingContext c, Entity e)
    {
        var row = Snapshot.EntityData(c, e, false);
        row.Remove("handle");
        if (row.Get("attributes") is List<Obj> attrs)
            foreach (var attr in attrs) attr.Remove("handle");
        return row;
    }

    internal static Obj Metadata(BlockTableRecord def) => new()
    {
        ["origin"] = XYZ(def.Origin), ["units"] = (int)def.Units, ["comments"] = def.Comments ?? "",
        ["scale"] = (int)def.BlockScaling, ["explodable"] = def.Explodable
    };
}

// Detached snapshots of all affected definitions, their direct inserts and the original
// selection. No database wrappers are kept in the proof across transactions or commands.
internal sealed record BlockScope(string DocumentId, string[] Names, long[] Sources)
{
    public Obj Read(DrawingContext c)
    {
        var table = c.Read<BlockTable>(c.Db.BlockTableId);
        var definitions = new Obj();
        var references = new Obj();
        var originals = new Obj();
        foreach (long h in Sources)
        {
            var e = c.Find(h) ?? throw new Fault("NOT_FOUND", "源对象消失。");
            originals[Hex(e.Handle)] = Snapshot.EntityData(c, e).Str("etag");
        }
        int count = 0;
        foreach (string name in Names)
        {
            if (!table.Has(name)) continue;
            var def = c.Read<BlockTableRecord>(table[name]);
            var members = BlockObjects.Members(c, def);
            if ((count += members.Length) > 30000) throw new Fault("BATCH_LIMIT", "关联定义成员超过三万。");
            var row = BlockObjects.Metadata(def);
            row["name"] = def.Name;
            row["members"] = members.Select(e => Snapshot.EntityData(c, e).Str("etag")).ToArray();
            definitions[Hex(def.Handle)] = row;
            using var ids = def.GetBlockReferenceIds(true, false);
            if (ids.Count + references.Count > 10000) throw new Fault("BATCH_LIMIT", "关联参照超过一万。");
            foreach (ObjectId id in ids)
            {
                var insert = c.Read<BlockReference>(id);
                BlockReader.GuardReference(c, insert);
                BlockObjects.Plain(insert);
                foreach (ObjectId attrId in insert.AttributeCollection)
                {
                    var attr = c.Read<AttributeReference>(attrId);
                    BlockObjects.Plain(attr);
                    if (attr.IsMTextAttribute) throw new Fault("PROTECTED_ATTRIBUTE", "不处理多行属性。");
                }
                if (insert.BlockTableRecord != def.ObjectId || !c.Read<BlockTableRecord>(insert.OwnerId).IsLayout)
                    throw new Fault("PROTECTED_BLOCK", "不处理嵌套或身份不明的受影响参照。");
                var info = Snapshot.EntityData(c, insert, false);
                info.Remove("name");
                info.Remove("definition");
                references.Add(Hex(insert.Handle), new Obj
                {
                    ["definition"] = Hex(def.Handle), ["owner"] = Hex(insert.OwnerId.Handle),
                    ["signature"] = info.Digest()
                });
            }
        }
        return new Obj { ["definitions"] = definitions, ["references"] = references, ["originals"] = originals };
    }

    public string Digest(Document doc, Transaction tx) => Read(new DrawingContext(doc, tx,
        new Obj { ["document_id"] = DocumentId, ["space"] = "Model" })).Digest();
}

internal sealed record BlockProof(BlockScope Scope, string Before, string After) : IChangeProof
{
    public bool Unchanged(Document doc, Transaction tx) => Scope.Digest(doc, tx) == After;
    public bool Restored(Document doc, Transaction tx) => Scope.Digest(doc, tx) == Before;
}

internal sealed class BlockWorkflow : IPreparedWrite
{
    private readonly DrawingContext c;
    private readonly string method, name;
    private readonly BlockTableRecord? source;
    private readonly Entity[] entities;
    private readonly string[] selected;
    private readonly BlockScope scope;
    private readonly Obj before;
    private readonly Point3d origin;
    private readonly Dictionary<long, long> clones = [];
    private readonly List<Obj> attributes = [];
    private readonly List<long> createdAttributes = [];
    private string? definition;
    private BlockProof? proof;
    private bool verified;
    private bool Switch => method == "switch_blocks";
    private bool Rename => method == "rename_block";
    public int AffectedCount => Switch ? entities.Length : Rename ? 1 + before.Map("references").Count :
        1 + entities.Length + attributes.Count;

    internal static IPreparedWrite Prepare(Document doc, Transaction tx, string method, JsonElement args) =>
        new BlockWorkflow(doc, tx, method, Json.Import(args));

    private BlockWorkflow(Document doc, Transaction tx, string method, Obj p)
    {
        this.method = method;
        c = new DrawingContext(doc, tx, p);
        if (c.Space != "Model" || doc.IsReadOnly || (int)c.Db.Insunits != p.Int("expected_insunits", 1, 255))
            throw new Fault("WRONG_DOCUMENT", "要求可写模型空间且单位一致。");
        string[] common = ["document_id", "space", "if_revision", "expected_insunits", "name"];
        name = p.Str("name", null, 255);
        if (name != name.Trim() || name.StartsWith('*') || name.Contains('|') || name.Any(char.IsControl))
            throw Fault.Invalid("块名非法。");
        try { SymbolUtilityServices.ValidateSymbolName(name, false); }
        catch (Gssoft.Gscad.Runtime.Exception) { throw Fault.Invalid("块名非法。"); }
        var table = c.Read<BlockTable>(c.Db.BlockTableId);
        if (!Switch && table.Has(name)) throw new Fault("BLOCK_EXISTS", "目标块名已被使用，拒绝覆盖。");
        BlockTableRecord Resolve(string key, string handle)
        {
            if (!table.Has(key)) throw new Fault("UNKNOWN_BLOCK", "未找到指定定义。");
            var record = c.Read<BlockTableRecord>(table[key]);
            Writer.GuardDefinition(record);
            if (record.Name != key || Hex(record.Handle) != handle)
                throw new Fault("STALE_BLOCK", "定义名称或句柄不匹配。");
            return record;
        }
        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { name };
        long[] originals = [];
        if (method == "create_block")
        {
            p.Only([..common, "base_point", "targets", "attributes"]);
            origin = Point(p.Get("base_point"), "base_point");
            entities = BlockObjects.Targets(c, p, 10000);
            foreach (var e in entities) BlockObjects.Guard(e);
            originals = entities.Select(e => e.Handle.Value).ToArray();
            if (p.Has("attributes"))
            {
                var tags = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                var styles = c.Read<TextStyleTable>(c.Db.TextStyleTableId);
                foreach (var item in p.Objects("attributes", 1, 64))
                {
                    item.Only("tag", "position", "height", "layer", "text_style", "default");
                    string tag = item.Str("tag", null, 64);
                    string text = item.Str("default", null, 1024, true);
                    string style = item.Str("text_style");
                    if (!tags.Add(tag) || tag != tag.ToUpperInvariant() || tag.Any(x => char.IsControl(x) ||
                        char.IsWhiteSpace(x) || x is '!' or '=' or '%') || text.Any(char.IsControl) ||
                        text.Contains("%<") || text.Contains(">%") || !styles.Has(style) ||
                        c.Read<TextStyleTableRecord>(styles[style]) is not { IsDependent: false, IsShapeFile: false })
                        throw Fault.Invalid("属性标记重复、含不可用字符或样式无效。");
                    attributes.Add(new Obj
                    {
                        ["tag"] = tag, ["position"] = XYZ(Point(item.Get("position"), "position")),
                        ["height"] = item.Num("height", null, 1e-6, 1e8), ["layer"] = c.WritableLayer(item.Str("layer")).Name,
                        ["text_style"] = c.Read<TextStyleTableRecord>(styles[style]).Name, ["text"] = text,
                        ["constant"] = false, ["invisible"] = false
                    });
                }
                if (entities.Length + attributes.Count > 10000) throw Fault.Invalid("块成员总数超过一万。");
            }
        }
        else if (method is "copy_block" or "rename_block")
        {
            p.Only([..common, "source_name", "source_definition"]);
            source = Resolve(p.Str("source_name"), p.Str("source_definition"));
            names.Add(source.Name);
            origin = source.Origin;
            entities = BlockObjects.Members(c, source);
            if (Rename)
            {
                using var refs = source.GetBlockReferenceIds(true, false);
                foreach (ObjectId id in refs) c.WritableLayer(c.Read<BlockReference>(id).Layer);
            }
        }
        else if (Switch)
        {
            p.Only([..common, "definition", "targets"]);
            source = Resolve(name, p.Str("definition"));
            origin = source.Origin;
            entities = BlockObjects.Targets(c, p);
            string[] Schema(BlockTableRecord def) => BlockObjects.Members(c, def).OfType<AttributeDefinition>()
                .Select(a => BlockObjects.Portable(c, a).Digest()).Order(StringComparer.Ordinal).ToArray();
            var schema = Schema(source);
            foreach (var e in entities)
            {
                if (e is not BlockReference b || b.BlockTableRecord == source.ObjectId)
                    throw Fault.Invalid("目标必须是另一普通块的现有参照。");
                BlockReader.GuardReference(c, b);
                GuardAssociations(b);
                c.WritableLayer(b.Layer);
                var old = c.Read<BlockTableRecord>(b.BlockTableRecord);
                if (names.Add(old.Name) && (!old.Origin.Equals(origin) || old.Units != source.Units
                    || old.BlockScaling != source.BlockScaling || !Schema(old).SequenceEqual(schema)))
                    throw new Fault("BLOCK_INCOMPATIBLE", "原点、单位、缩放规则或属性定义不兼容。");
            }
        }
        else throw Fault.Invalid("未知块操作。");
        selected = entities.Select(e => Hex(e.Handle)).ToArray();
        scope = new BlockScope(c.DocId, names.ToArray(), originals);
        before = scope.Read(c);
    }

    public JsonElement Preview() => Json.Export(new Obj
    {
        ["dry_run"] = true, ["committed"] = false, ["mode"] = method, ["name"] = name,
        ["base_point"] = XYZ(origin), ["affected_count"] = AffectedCount, ["source_preserved"] = !Rename,
        ["scope_digest"] = before.Digest(), ["references"] = before.Map("references"),
        ["source_handles"] = selected, ["new_attributes"] = attributes
    });

    public void Apply()
    {
        if (Switch)
        {
            foreach (var entity in entities)
            {
                var insert = (BlockReference)c.Tx.GetObject(entity.ObjectId, OpenMode.ForWrite);
                insert.BlockTableRecord = source!.ObjectId;
                insert.RecordGraphicsModified(true);
                insert.DowngradeOpen();
            }
            definition = Hex(source!.Handle);
        }
        else if (Rename)
        {
            var existing = (BlockTableRecord)c.Tx.GetObject(source!.ObjectId, OpenMode.ForWrite);
            existing.Name = name;
            existing.DowngradeOpen();
            definition = Hex(existing.Handle);
        }
        else
        {
            var table = (BlockTable)c.Tx.GetObject(c.Db.BlockTableId, OpenMode.ForWrite);
            var block = new BlockTableRecord();
            try
            {
                block.Name = name;
                block.Origin = origin;
                block.Units = source?.Units ?? c.Db.Insunits;
                if (source != null)
                {
                    block.Comments = source.Comments;
                    block.BlockScaling = source.BlockScaling;
                    block.Explodable = source.Explodable;
                }
                table.Add(block);
                c.Tx.AddNewlyCreatedDBObject(block, true);
            }
            finally { if (block.ObjectId.IsNull) block.Dispose(); }
            definition = Hex(block.Handle);
            using var ids = new ObjectIdCollection(entities.Select(e => e.ObjectId).ToArray());
            using var map = new IdMapping();
            c.Db.DeepCloneObjects(ids, block.ObjectId, map, false);
            foreach (var e in entities)
            {
                var pair = map[e.ObjectId];
                if (!pair.IsCloned || pair.Value == e.ObjectId)
                    throw new Fault("VERIFY_FAILED", "未生成独立的块成员。");
                clones.Add(e.Handle.Value, pair.Value.Handle.Value);
            }
            foreach (var item in attributes)
            {
                var p = (double[])item["position"];
                var att = new AttributeDefinition();
                try
                {
                    att.SetDatabaseDefaults(c.Db);
                    att.Position = new Point3d(p[0], p[1], p[2]);
                    att.TextStyleId = c.Read<TextStyleTable>(c.Db.TextStyleTableId)[item.Str("text_style")];
                    att.Height = item.Num("height");
                    att.Tag = att.Prompt = item.Str("tag");
                    att.TextString = (string)item["text"];
                    att.Invisible = att.Constant = false;
                    att.LayerId = c.WritableLayer(item.Str("layer")).ObjectId;
                    block.AppendEntity(att);
                    c.Tx.AddNewlyCreatedDBObject(att, true);
                    createdAttributes.Add(att.Handle.Value);
                }
                finally { if (att.ObjectId.IsNull) att.Dispose(); }
            }
        }
    }

    public void Check(Document doc, Transaction tx)
    {
        if (!c.Matches(doc)) throw new Fault("WRONG_DOCUMENT", "目标数据库已变化。");
        if (!ReferenceEquals(tx, c.Tx))
        {
            verified = proof != null && proof.Unchanged(doc, tx);
            if (!verified) throw new Fault("VERIFY_FAILED", "独立事务核对失败。");
            return;
        }
        var after = scope.Read(c);
        string digest = after.Digest();
        string original = before.Digest();
        var defs = after.Map("definitions");
        var record = defs.Map(definition!);
        if (record.Str("name") != name || Verification.Difference(XYZ(origin), record["origin"], 1e-8) != null)
            throw new Fault("VERIFY_FAILED", "新定义名称或基点不符。");
        if (Rename) record["name"] = before.Map("definitions").Map(definition!).Str("name");
        else if (Switch)
        {
            foreach (var e in entities)
            {
                var h = Hex(e.Handle);
                var row = after.Map("references").Map(h);
                if (row.Str("definition") != definition) throw new Fault("VERIFY_FAILED", "参照未切换。");
                row["definition"] = before.Map("references").Map(h).Str("definition");
            }
        }
        else
        {
            var block = c.Read<BlockTableRecord>(c.Read<BlockTable>(c.Db.BlockTableId)[name]);
            var members = BlockObjects.Members(c, block).ToDictionary(e => e.Handle.Value);
            if (members.Count != entities.Length + attributes.Count || block.Units != (source?.Units ?? c.Db.Insunits)
                || source != null && BlockObjects.Metadata(block).Digest() != BlockObjects.Metadata(source).Digest())
                throw new Fault("VERIFY_FAILED", "克隆元数据或数量有误。");
            foreach (var e in entities)
            {
                if (!members.TryGetValue(clones[e.Handle.Value], out var copy) || copy.OwnerId != block.ObjectId
                    || BlockObjects.Portable(c, e).Digest() != BlockObjects.Portable(c, copy).Digest())
                    throw new Fault("VERIFY_FAILED", "克隆几何、图层或样式不符。");
            }
            for (int i = 0; i < attributes.Count; i++)
                if (!members.TryGetValue(createdAttributes[i], out var att) || att is not AttributeDefinition
                    || Verification.Difference(attributes[i], Snapshot.EntityData(c, att), 1e-7) != null)
                    throw new Fault("VERIFY_FAILED", "属性定义读回不符。");
            defs.Remove(definition!);
        }
        if (after.Digest() != original) throw new Fault("VERIFY_FAILED", "源对象、变换、属性或未选参照发生变化。");
        proof = new BlockProof(scope, original, digest);
    }

    public bool Restored(Document doc, Transaction tx) => scope.Digest(doc, tx) == before.Digest();
    public IChangeProof DetachProof() => proof ?? throw Fault.Invalid("未生成块操作证据。");
    public JsonElement Receipt(string planId)
    {
        if (!verified) throw Fault.Invalid("未通过独立核对。");
        var result = c.Envelope();
        result["mode"] = method;
        result["committed"] = true;
        result["plan_id"] = planId;
        result["affected_count"] = AffectedCount;
        result["name"] = name;
        result["base_point"] = XYZ(origin);
        result["definition"] = definition!;
        result["handles"] = Switch ? selected : [definition!];
        result["member_handles"] = clones.Values.Concat(createdAttributes).Select(h => h.ToString("X")).ToArray();
        result["after_digest"] = proof!.After;
        return Json.Export(result);
    }
}
#endif

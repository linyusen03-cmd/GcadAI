using System.Text.Json;
using Gssoft.Gscad.ApplicationServices;
using Gssoft.Gscad.DatabaseServices;
using Gssoft.Gscad.Geometry;
using static GcadAI.Operations.DrawingContext;

namespace GcadAI.Operations;

// Disabled by default. The outer host must separately authorize the exact frozen plan.
// No writes to reference records, ancestor definitions, block tables or other objects.
internal sealed class SharedBlockBatch : IPreparedWrite
{
    private const int MaxReferences = 512;
    private const int MaxMembers = 512;
    private const int MaxInstances = 512;
    private readonly DrawingContext original;
    private readonly long[] path;
    private readonly State before;
    private readonly Batch edits;
    private readonly Obj expected, expectedWorld;
    private readonly string[] edited;
    private Proof? proof;
    private bool started, applied, verified;
    public int AffectedCount => before.Roots.Length;

    // Return only value data to the host. Use this manifest, not a caller-supplied count.
    internal static JsonElement Inspect(Document doc, Transaction tx, JsonElement args)
    {
        var p = Json.Import(args);
        p.Only("document_id", "space", "path");
        var c = new DrawingContext(doc, tx, p);
        var state = Capture(c, p.Words("path", 8).Select(HandleValue).ToArray());
        return Json.Export(state.Manifest);
    }

    internal static SharedBlockBatch Prepare(Document doc, Transaction tx, JsonElement args)
    {
        var p = Json.Import(args);
        p.Only("document_id", "space", "expected_insunits", "if_revision", "path", "definition", "confirm_name",
            "mode", "scope", "updates");
        if (p.Str("mode") != "shared_definition" || p.Get("if_revision") is not long revision || revision < 0)
            throw Fault.Invalid("Explicit shared_definition mode and a fresh source revision are required.");
        var c = new DrawingContext(doc, tx, p);
        if (doc.IsReadOnly) throw new Fault("READ_ONLY", "Drawing is read-only.");
        if (p.Int("expected_insunits", 1, 255) != (int)c.Db.Insunits)
            throw new Fault("UNIT_MISMATCH", "Drawing units changed.");
        return new SharedBlockBatch(c, p);
    }

    private SharedBlockBatch(DrawingContext c, Obj p)
    {
        original = c;
        path = p.Words("path", 8).Select(HandleValue).ToArray();
        before = Capture(c, path);
        if (p.Str("definition") != before.Definition || p.Str("confirm_name") != before.Name ||
            p.Map("scope").Digest() != before.Digest)
            throw new Fault("STALE_IMPACT", "The full approved shared-definition scope must match the current drawing.");
        var local = new DrawingContext(c, new BlockPath(c, path).Definitions[^1]);
        var changes = p.Objects("updates", 1, 64);
        expected = new Obj(before.Members);
        var handles = new HashSet<string>(StringComparer.Ordinal);
        foreach (var edit in changes)
        {
            edit.Only("handle", "etag", "set");
            string h = edit.Str("handle");
            if (!handles.Add(h) || !before.Members.Has(h))
                throw Fault.Invalid("Target must be a unique, immediate member of the approved leaf.");
            var prior = before.Members.Map(h);
            if (prior.Str("etag") != edit.Str("etag", null, 64))
                throw new Fault("STALE_ENTITY", "Member changed: " + h);
            var row = new Obj(prior);
            var change = edit.Map("set");
            if (row.Str("type") == "Line")
            {
                change.Only("start", "end");
                foreach (var key in change.Keys)
                    row[key] = Coordinates.XYZ(Coordinates.Point(change[key], key));
                row["length"] = Point(row, "start").DistanceTo(Point(row, "end"));
            }
            else if (row.Str("type") == "Text")
            {
                change.Only("text");
                row["text"] = change.Str("text", null, 2048);
            }
            else throw new Fault("PROTECTED_BLOCK",
                "Only line endpoints and plain text may change in a shared definition. Use isolation for other edits.");
            if (Verification.Difference(row, prior, 1e-7) == null)
                throw Fault.Invalid("Every approved member must have an effective edit.");
            // The post-edit native fingerprint is established by the precommit check.
            row.Remove("etag");
            expected[h] = row;
        }
        edited = handles.Order(StringComparer.Ordinal).ToArray();
        edits = new Batch(local, p, false);
        expectedWorld = World(expected, before.Placements);
    }

    private static Point3d Point(Obj row, string field)
    {
        var p = (double[])row[field];
        return new Point3d(p[0], p[1], p[2]);
    }

    private static Obj World(Obj members, SortedDictionary<string, Matrix3d> placements)
    {
        if ((long)placements.Count * members.Count > 4096)
            throw new Fault("BATCH_LIMIT", "More than 4096 visible member instances.");
        var result = new Obj();
        foreach (var (key, transform) in placements)
        {
            var rows = new Obj();
            foreach (string handle in members.Keys)
            {
                var member = members.Map(handle);
                double[] Wcs(string field)
                {
                    var point = Coordinates.XYZ(Point(member, field).TransformBy(transform));
                    if (!point.All(v => double.IsFinite(v) && Math.Abs(v) <= 1e12))
                        throw Fault.Invalid("Invalid transformed coordinate.");
                    return point;
                }
                if (member.Str("type") == "Line")
                    rows[handle] = new Obj { ["start"] = Wcs("start"), ["end"] = Wcs("end") };
                else if (member.Str("type") == "Text")
                {
                    double angle = member.Num("rotation") / Angles.Degrees;
                    var direction = new Vector3d(Math.Cos(angle), Math.Sin(angle), 0).TransformBy(transform);
                    if (!(direction.Length > 0) || !double.IsFinite(direction.Length))
                        throw Fault.Invalid("Invalid transformed text direction.");
                    rows[handle] = new Obj
                    {
                        ["position"] = Wcs("position"),
                        ["text"] = member.Str("text", null, 2048, true),
                        ["height"] = member.Num("height") * direction.Length,
                        ["rotation"] = (Math.Atan2(direction.Y, direction.X) * Angles.Degrees + 360) % 360
                    };
                }
                else
                {
                    // Untargeted annotations and outlines are part of the frozen scope.
                    // Dimension measurements remain in the definition's units.
                    var points = new Obj();
                    foreach (string field in new[] { "start", "end", "center", "position", "dim_line_point", "text_position" })
                        if (member.Has(field)) points[field] = Wcs(field);
                    if (member.Get("vertices") is double[][] vertices)
                        points["vertices"] = vertices.Select(p => Coordinates.XYZ(
                            new Point3d(p[0], p[1], p[2]).TransformBy(transform))).ToArray();
                    rows[handle] = points;
                }
            }
            result[key] = rows;
        }
        return result;
    }

    private static void Plain(DrawingContext c, Entity entity)
    {
        using var xdata = entity.XData;
        if (!entity.Visible || entity.HasFields || entity.IsAProxy || xdata != null || !entity.ExtensionDictionary.IsNull)
            throw new Fault("PROTECTED_BLOCK", "Hidden, field-backed, proxy or annotated member: " + Hex(entity.Handle));
        GuardAssociations(entity);
        c.WritableLayer(entity.Layer);
    }

    private static Obj Member(DrawingContext c, Entity entity)
    {
        Plain(c, entity);
        if (entity.GetType() == typeof(Line) && entity is Line l)
        {
            if (l.Thickness != 0 || l.Length < 1e-8) throw Fault.Invalid("Expected nondegenerate zero-thickness lines.");
        }
        else if (entity.GetType() == typeof(DBText) && entity is DBText t)
        {
            if (!t.IsDefaultAlignment || t.Thickness != 0 || !t.Normal.IsEqualTo(Vector3d.ZAxis) ||
                t.IsMirroredInX || t.IsMirroredInY || t.Oblique != 0 || t.TextString.Length > 2048 ||
                c.Read<TextStyleTableRecord>(t.TextStyleId).IsDependent)
                throw new Fault("PROTECTED_BLOCK", "Only plain, local, default-aligned text may participate.");
        }
        else if (entity is not (AlignedDimension or RotatedDimension or Circle or Arc or Polyline or MText or DBPoint))
            throw new Fault("PROTECTED_BLOCK", "Unsupported shared-definition member.");
        var row = Snapshot.EntityData(c, entity);
        if (entity is Dimension && row.Get("text") == null) row["text"] = "";
        if (row.Values.Any(value => value == null))
            throw new Fault("PROTECTED_BLOCK", "Incomplete shared-definition member data.");
        Angles.Export(row);
        return row;
    }

    // Enumerate resident owners independently of GetBlockReferenceIds. A partial
    // comparison, unknown proxy or external/deferred definition cannot authorize a write.
    private static Dictionary<ObjectId, List<BlockReference>> Index(DrawingContext c)
    {
        var index = new Dictionary<ObjectId, List<BlockReference>>();
        int count = 0;
        foreach (ObjectId id in c.Read<BlockTable>(c.Db.BlockTableId))
        {
            if (id.IsNull || id.IsErased) continue;
            var owner = c.Read<BlockTableRecord>(id);
            if (owner.IsDependent || owner.IsFromExternalReference || owner.IsFromOverlayReference || owner.IsUnloaded)
                throw new Fault("INCOMPLETE_IMPACT", "External or unloaded definitions are not supported.");
            foreach (ObjectId child in owner)
            {
                if (child.IsNull || child.IsErased) continue;
                if (++count > 50000) throw new Fault("SCAN_LIMIT", "Too many resident members to verify sharing.");
                var entity = c.Read<Entity>(child);
                if (entity.OwnerId != id || entity.IsAProxy)
                    throw new Fault("INCOMPLETE_IMPACT", "Unresolved resident object.");
                if (entity is not BlockReference block) continue;
                if (!index.TryGetValue(block.BlockTableRecord, out var refs))
                    index.Add(block.BlockTableRecord, refs = []);
                refs.Add(block);
            }
        }
        return index;
    }

    private sealed record State(string Name, string Definition, string[] Roots, Obj Graph, Obj Members,
        SortedDictionary<string, Matrix3d> Placements, Obj WorldRows, Obj Manifest, string Digest);

    private static State Capture(DrawingContext c, long[] path)
    {
        if (!c.Db.TileMode || c.Space != "Model" || c.Owner.ObjectId != c.Db.CurrentSpaceId ||
            (int)c.Db.Insunits is not (4 or 6))
            throw new Fault("UNSUPPORTED_CONTEXT", "Use a model-space drawing in millimeters or meters.");
        var leaf = new BlockPath(c, path).Definitions[^1];
        var index = Index(c);
        var queue = new Queue<BlockTableRecord>();
        queue.Enqueue(leaf);
        var definitions = new Obj();
        var members = new Obj();
        var direct = new Obj();
        var indirect = new Obj();
        var roots = new SortedSet<string>(StringComparer.Ordinal);
        var placements = new SortedDictionary<string, Matrix3d>(StringComparer.Ordinal);
        var reached = new HashSet<ObjectId>();
        var nested = new HashSet<ObjectId>();
        var layers = new Obj();
        int total = 0;
        void PinLayer(Entity e)
        {
            var layer = c.WritableLayer(e.Layer);
            layers[Hex(layer.Handle)] = DescribeLayer(layer).Digest();
        }

        while (queue.TryDequeue(out var def))
        {
            var name = Hex(def.Handle);
            if (definitions.Has(name)) continue;
            Writer.GuardDefinition(def);
            using var data = def.XData;
            if (data != null || !def.ExtensionDictionary.IsNull || def.HasAttributeDefinitions)
                throw new Fault("PROTECTED_BLOCK", "Definition metadata or attributes require separate handling.");
            bool target = def.ObjectId == leaf.ObjectId;
            var owned = new List<string>();
            var protectedMembers = new Obj();
            foreach (ObjectId id in def)
            {
                if (id.IsNull || id.IsErased) continue;
                if (++total > MaxMembers) throw new Fault("BATCH_LIMIT", "Too many related members.");
                var e = c.Read<Entity>(id);
                PinLayer(e);
                string h = Hex(e.Handle);
                owned.Add(h);
                if (e is BlockReference)
                {
                    if (target) throw Fault.Invalid("Select a leaf definition, not a container.");
                    nested.Add(id);
                }
                else if (target) members.Add(h, Member(c, e));
                else protectedMembers.Add(h, Member(c, e));
            }
            definitions.Add(name, new Obj
            {
                ["name"] = def.Name,
                ["origin"] = Coordinates.XYZ(def.Origin),
                ["units"] = (int)def.Units,
                ["comments"] = def.Comments ?? "",
                ["scaling"] = (int)def.BlockScaling,
                ["explodable"] = def.Explodable,
                ["members"] = owned,
                ["protected_members"] = protectedMembers
            });
            if (!index.TryGetValue(def.ObjectId, out var users) || users.Count == 0)
                throw new Fault("INCOMPLETE_IMPACT", "An affected definition has no reachable model reference.");
            using var native = def.GetBlockReferenceIds(true, false);
            if (native.Count != users.Count || !users.Select(x => x.ObjectId).ToHashSet().SetEquals(native.Cast<ObjectId>()))
                throw new Fault("INCOMPLETE_IMPACT", "Native and independently enumerated references differ.");
            foreach (var block in users)
            {
                if (!reached.Add(block.ObjectId) || reached.Count > MaxReferences)
                    throw new Fault("INCOMPLETE_IMPACT", "Duplicate or excessive references.");
                BlockReader.GuardReference(c, block);
                Plain(c, block);
                PinLayer(block);
                var scale = block.ScaleFactors;
                if (block.AttributeCollection.Count != 0 || !block.Normal.IsEqualTo(Vector3d.ZAxis) ||
                    !(scale.X >= 1e-6 && scale.X <= 1e6 && scale.X == scale.Y && scale.Y == scale.Z))
                    throw new Fault("PROTECTED_BLOCK", "Expected ordinary WCS +Z references with positive uniform scale.");
                string h = Hex(block.Handle);
                var owner = c.Read<BlockTableRecord>(block.OwnerId);
                if (owner.IsLayout)
                {
                    if (owner.ObjectId != c.Owner.ObjectId)
                        throw new Fault("WRONG_SPACE", "A reference also occurs outside the current model.");
                    roots.Add(h);
                }
                else queue.Enqueue(owner);
                var row = Snapshot.EntityData(c, block);
                Angles.Export(row);
                row["owner"] = Hex(owner.Handle);
                row["definition_handle"] = name;
                (target ? direct : indirect).Add(h, row);
            }
        }
        if (members.Count == 0 || !nested.IsSubsetOf(reached))
            throw new Fault("INCOMPLETE_IMPACT", "Empty leaf or unrelated child definitions in an affected container.");

        // A single resident child reference can occur under many parent placements.
        var chain = new List<string>();
        var stack = new HashSet<ObjectId>();
        void Walk(ObjectId definition, Matrix3d child)
        {
            if (chain.Count >= 8 || !stack.Add(definition))
                throw new Fault("INCOMPLETE_IMPACT", "Cyclic or deep shared block.");
            foreach (var block in index[definition])
            {
                chain.Add(Hex(block.Handle));
                var matrix = block.BlockTransform * child;
                if (block.OwnerId == c.Owner.ObjectId)
                {
                    if (placements.Count >= MaxInstances)
                        throw new Fault("BATCH_LIMIT", "Too many shared placements.");
                    placements.Add(string.Join("/", chain.AsEnumerable().Reverse()), matrix);
                }
                else Walk(block.OwnerId, matrix);
                chain.RemoveAt(chain.Count - 1);
            }
            stack.Remove(definition);
        }
        Walk(leaf.ObjectId, Matrix3d.Identity);
        var selected = path.Select(h => h.ToString("X")).ToArray();
        if (!placements.ContainsKey(string.Join("/", selected)))
            throw new Fault("INCOMPLETE_IMPACT", "The requested path is not in the verified set.");
        var graph = c.Envelope();
        graph["insunits"] = (int)c.Db.Insunits;
        graph["path"] = selected;
        graph["definition"] = Hex(leaf.Handle);
        graph["name"] = leaf.Name;
        graph["definitions"] = definitions;
        graph["direct"] = direct;
        graph["indirect"] = indirect;
        graph["direct_count"] = direct.Count;
        graph["indirect_count"] = indirect.Count;
        graph["member_count"] = total;
        graph["roots"] = roots.ToArray();
        graph["root_count"] = roots.Count;
        graph["layers"] = layers;
        graph["instance_count"] = placements.Count;
        graph["to_wcs"] = placements.ToDictionary(p => p.Key, p => p.Value.ToArray());
        var geometry = World(members, placements);
        var manifest = new Obj { ["graph"] = graph, ["members"] = members, ["wcs"] = geometry };
        // Normalize JSON numeric representation before comparing an echoed scope.
        var normalized = Json.Import(Json.Export(manifest));
        if (Json.Bytes(normalized).Length > 512 * 1024)
            throw new Fault("BATCH_LIMIT", "Shared definition scope exceeds 512 KiB.");
        return new State(leaf.Name, Hex(leaf.Handle), roots.ToArray(), graph, members, placements,
            geometry, normalized, normalized.Digest());
    }

    public JsonElement Preview()
    {
        if (started) throw Fault.Invalid("Cannot preview a spent batch.");
        var result = original.Envelope();
        result["mode"] = "shared_definition";
        result["dry_run"] = true;
        result["committed"] = false;
        result["scope"] = before.Manifest;
        result["scope_etag"] = before.Digest;
        result["affected_count"] = AffectedCount;
        result["count"] = edited.Length;
        result["changed_members"] = edited;
        result["expected_members"] = expected;
        result["expected_wcs"] = expectedWorld;
        return Json.Export(result);
    }

    public void Apply()
    {
        if (started || original.Tx.IsDisposed || !original.Matches(original.Doc) || original.Doc.IsReadOnly)
            throw Fault.Invalid("Shared block plan is spent or detached.");
        started = true;
        var snapshot = Capture(new DrawingContext(original.Doc, original.Tx, original.Envelope()), path);
        if (snapshot.Digest != before.Digest) throw new Fault("STALE_IMPACT", "Shared scope changed before apply.");
        var leaf = new BlockPath(original, path).Definitions[^1];
        edits.Apply(new DrawingContext(original, leaf));
        applied = true;
    }

    private DrawingContext Bind(Document doc, Transaction tx)
    {
        if (!original.Matches(doc)) throw new Fault("WRONG_DOCUMENT", "The source drawing changed.");
        return new DrawingContext(doc, tx, original.Envelope());
    }

    public void Check(Document doc, Transaction tx)
    {
        verified = false;
        if (!applied) throw Fault.Invalid("Apply did not complete.");
        var c = Bind(doc, tx);
        var after = Capture(c, path);
        var leaf = new BlockPath(c, path).Definitions[^1];
        edits.Check(new DrawingContext(c, leaf));
        if (after.Graph.Digest() != before.Graph.Digest() || after.Digest == before.Digest ||
            Verification.Difference(expected, after.Members, 1e-7) != null ||
            Verification.Difference(expectedWorld, after.WorldRows, 1e-7) != null)
            throw new Fault("VERIFY_FAILED", "Reference graph, local state or WCS output mismatch.");
        foreach (string h in edited)
            if (after.Members.Map(h).Str("etag") == before.Members.Map(h).Str("etag"))
                throw new Fault("VERIFY_FAILED", "Unchanged target: " + h);
        if (ReferenceEquals(original.Tx, tx))
        {
            proof = new Proof(original.DocId, original.Space, doc.Database.Filename, path.ToArray(), before.Digest, after.Digest);
            return;
        }
        if (proof == null || after.Digest != proof.After)
            throw new Fault("VERIFY_FAILED", "Missing precommit checks or independent scope mismatch.");
        verified = true;
    }

    public bool Restored(Document doc, Transaction tx) => Capture(Bind(doc, tx), path).Digest == before.Digest;

    public IChangeProof DetachProof() => proof ?? throw Fault.Invalid("Precommit checks required.");

    public JsonElement Receipt(string planId)
    {
        if (!verified || proof == null) throw Fault.Invalid("Independent shared-definition readback required.");
        var result = original.Envelope();
        result["mode"] = "shared_definition";
        result["plan_id"] = planId;
        result["dry_run"] = false;
        result["committed"] = true;
        result["saved"] = false;
        result["count"] = edited.Length;
        result["affected_count"] = AffectedCount;
        result["handles"] = before.Roots;
        result["changed_members"] = edited;
        result["definition"] = before.Definition;
        result["name"] = before.Name;
        result["before_etag"] = proof.Before;
        result["after_etag"] = proof.After;
        result["direct_count"] = before.Graph["direct_count"];
        result["indirect_count"] = before.Graph["indirect_count"];
        result["instance_count"] = before.Placements.Count;
        return Json.Export(result);
    }

    private sealed record Proof(string DocumentId, string Space, string Filename, long[] Path, string Before, string After) : IChangeProof
    {
        private string Digest(Document doc, Transaction tx)
        {
            if (!StringComparer.OrdinalIgnoreCase.Equals(doc.Database.Filename, Filename))
                throw new Fault("WRONG_DOCUMENT", "Shared proof belongs to another drawing.");
            var binding = new Obj { ["document_id"] = DocumentId, ["space"] = Space };
            return Capture(new DrawingContext(doc, tx, binding), Path).Digest;
        }
        public bool Unchanged(Document doc, Transaction tx) => Digest(doc, tx) == After;
        public bool Restored(Document doc, Transaction tx) => Digest(doc, tx) == Before;
    }
}

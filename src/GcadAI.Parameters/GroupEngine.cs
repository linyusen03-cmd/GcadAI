using System.Text.Json;
using GcadAI.Operations;
using Gssoft.Gscad.ApplicationServices;
using Gssoft.Gscad.DatabaseServices;
using Gssoft.Gscad.Geometry;
using static GcadAI.Operations.DrawingContext;

namespace GcadAI.Parameters;

internal static class GroupEngine
{
    internal static JsonElement Read(Document doc, Transaction tx, string method, JsonElement args)
    {
        if (method != "read_group") throw new Fault("METHOD_NOT_FOUND", "Expected read_group.");
        var p = GroupData.Parse(method, args);
        var c = new DrawingContext(doc, tx, p);
        var data = GroupStore.Read(c, p.Str("group_id"));
        return Json.Export(Result(c.DocId, data));
    }

    internal static Obj Result(string docId, Obj data) => new(data)
    {
        ["document_id"] = docId,
        ["group_etag"] = data.Digest(),
        ["count"] = data.Objects("members").Length
    };

    internal static GroupBatch Prepare(Document doc, Transaction tx, string method, JsonElement args)
    {
        if (method is not ("create_group" or "update_group")) throw new Fault("METHOD_NOT_FOUND", "Unknown group action.");
        var p = GroupData.Parse(method, args);
        var c = new DrawingContext(doc, tx, p);
        if (doc.IsReadOnly) throw new Fault("READ_ONLY", "Drawing is read-only.");
        if ((int)c.Db.Insunits != p.Int("expected_insunits", 1, 255)) throw new Fault("UNIT_MISMATCH", "Drawing units differ.");
        return new GroupBatch(c, p, method == "create_group");
    }
}

internal sealed class GroupBatch : IPreparedWrite
{
    private sealed record Part(string Id, string Role, Mutation Change, object? LinePoint);
    private readonly DrawingContext original;
    private readonly Obj binding, data;
    private readonly string groupId;
    private readonly string? before;
    private readonly List<Part> parts = [];
    private readonly List<long> added = [];
    private GroupProof? proof;
    private bool started, applied, verified;
    public int AffectedCount => parts.Count;

    internal GroupBatch(DrawingContext c, Obj p, bool create)
    {
        original = c;
        binding = c.Envelope();
        groupId = p.Str("group_id");
        data = new Obj
        {
            ["group_id"] = groupId,
            ["schema_version"] = GroupData.Schema,
            ["space"] = c.Space,
            ["insunits"] = (int)c.Db.Insunits,
            ["parameters"] = p.Map("parameters")
        };
        if (create)
        {
            if (!GroupStore.Absent(c, groupId)) throw new Fault("GROUP_CONFLICT", "Group ID or orphaned marker already exists.");
            data["relations"] = p.List("relations", 0, 512);
            data["version"] = 1;
            foreach (var member in p.Objects("members"))
            {
                var entity = member.Map("entity");
                var op = Writer.Prepare(c, entity, true, []);
                if (op.Kind is "AlignedDimension" or "RotatedDimension")
                    DimensionGeometry(c, op, entity, null);
                parts.Add(new Part(member.Str("id"), member.Str("role"), op, entity.Get("dim_line_point")));
            }
        }
        else
        {
            var previous = GroupStore.Read(c, groupId);
            GroupData.CheckUpdate(p, previous);
            before = previous.Digest();
            data["relations"] = previous.List("relations", 0, 512);
            data["version"] = previous.Int("version", 1, int.MaxValue - 1) + 1;
            var changes = p.Objects("updates").ToDictionary(u => u.Str("id"), u => u.Map("set"));
            foreach (var member in previous.Objects("members"))
            {
                var change = changes[member.Str("id")];
                var entity = c.Find(HandleValue(member.Str("handle"))) ?? throw new Fault("GROUP_MISSING", "Missing member.");
                var edit = new Obj { ["handle"] = member["handle"], ["etag"] = member["etag"], ["set"] = change };
                if (entity is Dimension)
                {
                    change.Only("start", "end", "dim_line_point");
                    // Reuse pinned target, layer, association and style checks. Geometry is changed in place.
                    edit["set"] = new Obj { ["layer"] = entity.Layer };
                }
                var op = Writer.Prepare(c, edit, false, []);
                if (entity is Dimension dim) DimensionGeometry(c, op, change, dim);
                parts.Add(new Part(member.Str("id"), member.Str("role"), op, change.Get("dim_line_point")));
            }
        }
        if (parts.Sum(x => x.Change.VertexCount) > 4096) throw new Fault("GROUP_LIMIT", "Too many stored vertices.");
    }

    private static void DimensionGeometry(DrawingContext c, Mutation op, Obj fields, Dimension? current)
    {
        Point3d a = Coordinates.Point(fields.Get("start"), "start"), b = Coordinates.Point(fields.Get("end"), "end");
        var line = Coordinates.Point(fields.Get("dim_line_point"), "dim_line_point");
        if (Math.Abs(a.Z - b.Z) > 1e-8 || Math.Abs(line.Z - a.Z) > 1e-8 ||
            (current != null && !current.Normal.IsEqualTo(Vector3d.ZAxis)))
            throw Fault.Invalid("Group dimensions must be coplanar in WCS XY.");
        string style = current?.DimensionStyleName ?? fields.Str("dim_style");
        var styles = c.Read<DimStyleTable>(c.Db.DimStyleTableId);
        var record = c.Read<DimStyleTableRecord>(styles[style]);
        if (record.IsDependent || Math.Abs(record.Dimlfac - 1) > 1e-12 ||
            (current?.DimensionText ?? fields.Str("text", "", 1024, true)) is not ("" or "<>"))
            throw Fault.Invalid("Use an unscaled local dimension style and automatic measurement text.");
        double rotation = current is RotatedDimension rd ? rd.Rotation : fields.Num("rotation", 0);
        double length = op.Kind == "RotatedDimension"
            ? Math.Abs((b.X - a.X) * Math.Cos(rotation) + (b.Y - a.Y) * Math.Sin(rotation))
            : a.DistanceTo(b);
        if (!(length > 1e-8)) throw Fault.Invalid("Zero dimension span.");
        op.Expected["start"] = Coordinates.XYZ(a);
        op.Expected["end"] = Coordinates.XYZ(b);
        op.Expected["dim_style"] = record.Name;
        // The native application can slide the defining point along the same dimension line.
        double angle = op.Kind == "RotatedDimension" ? rotation : Math.Atan2(b.Y - a.Y, b.X - a.X);
        op.ExtraCheck = (_, e) =>
        {
            var actual = e is AlignedDimension al ? al.DimLinePoint : ((RotatedDimension)e).DimLinePoint;
            if (!GroupData.SameLine(angle, actual.X - line.X, actual.Y - line.Y, actual.Z - line.Z) ||
                !(((Dimension)e).Dimscale > 0) || Math.Abs(((Dimension)e).Dimlfac - 1) > 1e-12)
                throw new Fault("VERIFY_FAILED", "Dimension line or scaling differs.");
        };
        op.Expected["measurement"] = length;
        if (op.Kind == "RotatedDimension") op.Expected["rotation"] = rotation;
        if (current == null)
        {
            op.AfterAppend += (_, e) => ((Dimension)e).RecomputeDimensionBlock(true);
            return;
        }
        op.Configure += (_, e) =>
        {
            if (e is AlignedDimension al) { al.XLine1Point = a; al.XLine2Point = b; al.DimLinePoint = line; }
            else if (e is RotatedDimension rot) { rot.XLine1Point = a; rot.XLine2Point = b; rot.DimLinePoint = line; }
            else throw Fault.Invalid("Unsupported group dimension.");
            ((Dimension)e).RecomputeDimensionBlock(true);
        };
    }

    public JsonElement Preview()
    {
        if (started) throw Fault.Invalid("Batch already started.");
        var result = new Obj(data)
        {
            ["document_id"] = original.DocId,
            ["dry_run"] = true,
            ["committed"] = false,
            ["count"] = AffectedCount,
            ["affected_count"] = AffectedCount,
            ["members"] = parts.Select(part =>
            {
                var expected = new Obj(part.Change.Expected);
                if (part.LinePoint != null) expected["dim_line_point"] = part.LinePoint;
                Angles.Export(expected);
                var row = new Obj { ["id"] = part.Id, ["role"] = part.Role, ["expected"] = expected };
                if (!part.Change.Creating)
                {
                    row["handle"] = part.Change.Handle.ToString("X");
                    row["etag"] = part.Change.BeforeTag;
                }
                return row;
            }).ToArray()
        };
        if (before != null) result["group_etag"] = before;
        return Json.Export(result);
    }

    public void Apply()
    {
        if (started || original.Tx.IsDisposed) throw Fault.Invalid("Expired group batch.");
        if (!original.Matches(original.Doc)) throw new Fault("WRONG_DOCUMENT", "Database changed before group edit.");
        started = true;
        var c = original;
        if (before == null) c.Tx.GetObject(c.Owner.ObjectId, OpenMode.ForWrite);
        foreach (var part in parts) part.Change.Apply(c);
        var members = new List<object>();
        foreach (var part in parts)
        {
            part.Change.Check(c);
            var entity = c.Find(part.Change.Handle) ?? throw new Fault("VERIFY_FAILED", "Member not found.");
            var actual = GroupStore.SnapshotOf(c, entity);
            members.Add(new Obj
            {
                ["id"] = part.Id,
                ["role"] = part.Role,
                ["handle"] = Hex(entity.Handle),
                ["etag"] = actual["etag"],
                ["actual"] = actual
            });
        }
        data["members"] = members;
        GroupStore.Save(c, data, before == null, added);
        applied = true;
    }

    private DrawingContext Bind(Document doc, Transaction tx)
    {
        if (!original.Matches(doc))
            throw new Fault("WRONG_DOCUMENT", "Group document changed.");
        return new DrawingContext(doc, tx, binding);
    }

    public void Check(Document doc, Transaction tx)
    {
        if (!applied) throw Fault.Invalid("Apply did not finish.");
        verified = false;
        var c = Bind(doc, tx);
        foreach (var part in parts) part.Change.Check(c);
        string digest = GroupStore.Read(c, groupId).Digest();
        if (digest != data.Digest()) throw new Fault("VERIFY_FAILED", "Group record mismatch.");
        if (ReferenceEquals(original.Tx, tx))
            proof = new GroupProof(binding, groupId, before, digest, CreatedHandles());
        else
        {
            if (proof == null || proof.After != digest) throw new Fault("VERIFY_FAILED", "Group readback is not confirmed.");
            verified = true;
        }
    }

    private long[] CreatedHandles() => added.Concat(parts.Where(p => p.Change.Creating && p.Change.Handle != 0)
        .Select(p => p.Change.Handle)).ToArray();

    public IChangeProof DetachProof() => CaptureProof();
    public GroupProof CaptureProof() => proof ?? throw Fault.Invalid("Precommit verification required.");

    public bool Restored(Document doc, Transaction tx) =>
        GroupProof.Restored(Bind(doc, tx), groupId, before, CreatedHandles());

    public JsonElement Receipt(string planId)
    {
        if (!verified) throw Fault.Invalid("Independent readback required.");
        var result = GroupEngine.Result(original.DocId, data);
        result["plan_id"] = planId;
        result["affected_count"] = AffectedCount;
        result["handles"] = parts.Select(p => p.Change.Handle.ToString("X")).ToArray();
        result["dry_run"] = false;
        result["committed"] = true;
        result["saved"] = false;
        return Json.Export(result);
    }
}

// Only value data leaves the command. The host independently validates document and undo eligibility.
internal sealed record GroupProof(Obj Binding, string GroupId, string? Before, string After, long[] Created) : IChangeProof
{
    public bool Unchanged(Document doc, Transaction tx) =>
        GroupStore.Read(new DrawingContext(doc, tx, Binding), GroupId).Digest() == After;

    public bool Restored(Document doc, Transaction tx) =>
        Restored(new DrawingContext(doc, tx, Binding), GroupId, Before, Created);

    internal static bool Restored(DrawingContext c, string id, string? before, long[] created) =>
        before == null ? GroupStore.Absent(c, id) && !created.Any(h => LayerBatch.Exists(c, h))
            : GroupStore.Read(c, id).Digest() == before;
}

using System.Text.Json;
using GcadAI.Operations;

namespace GcadAI.Parameters;

internal static class GroupData
{
    internal const int Schema = 1;
    internal const int MaxMembers = 128;
    internal const int MaxBytes = 256 * 1024;

    internal static string Id(Obj row, string key)
    {
        string value = row.Str(key, null, 64);
        if (!value.All(c => char.IsAsciiLetterOrDigit(c) || c is '_' or '-'))
            throw Fault.Invalid("Expected an ASCII identifier: " + key);
        return value;
    }

    internal static string LengthUnit(int insunits) => insunits switch
    {
        1 => "in",
        2 => "ft",
        4 => "mm",
        5 => "cm",
        6 => "m",
        7 => "km",
        _ => throw new Fault("UNIT_MISMATCH", "Unsupported drawing units for parameter groups.")
    };

    internal static Obj Parse(string method, JsonElement input)
    {
        var p = Json.Import(input);
        p.Str("document_id");
        p.Str("space");
        Id(p, "group_id");
        if (method == "read_group")
        {
            p.Only("document_id", "space", "group_id");
            return p;
        }
        if (p.Get("if_revision") is not long revision || revision < 0)
            throw Fault.Invalid("Specify if_revision.");
        int units = p.Int("expected_insunits", 1, 255);
        Parameters(p.Map("parameters"), units);
        switch (method)
        {
            case "create_group":
                p.Only("document_id", "space", "group_id", "if_revision", "expected_insunits", "parameters", "relations", "members");
                var ids = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                foreach (var member in p.Objects("members", 1, MaxMembers))
                {
                    member.Only("id", "role", "entity");
                    if (!ids.Add(Id(member, "id"))) throw new Fault("GROUP_CONFLICT", "Duplicate member ID.");
                    member.Str("role", null, 64);
                    var item = member.Map("entity");
                    if (item.Str("type") is not ("Line" or "Circle" or "Arc" or "Point" or "Polyline" or "Text" or
                        "MText" or "AlignedDimension" or "RotatedDimension"))
                        throw new Fault("UNSUPPORTED_ENTITY", "Group member type is not supported.");
                    if (item.Has("style_from")) throw Fault.Invalid("Specify styles explicitly for persistent groups.");
                    if (item.Str("type") is "AlignedDimension" or "RotatedDimension") item.Str("dim_style");
                    if (item.Str("type") is "Text" or "MText") item.Str("text_style");
                    Angles.Import(item);
                }
                Links(p, p.Objects("members").Select(m => m.Str("id")).ToHashSet(StringComparer.Ordinal));
                break;
            case "update_group":
                p.Only("document_id", "space", "group_id", "if_revision", "expected_insunits", "group_etag", "parameters", "updates");
                p.Str("group_etag", null, 64);
                var changed = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                foreach (var row in p.Objects("updates", 1, MaxMembers))
                {
                    row.Only("id", "set");
                    if (!changed.Add(Id(row, "id"))) throw new Fault("GROUP_CONFLICT", "Duplicate update ID.");
                    var change = row.Map("set");
                    if (change.Count == 0 || change.Has("style_from")) throw Fault.Invalid("Specify a concrete change for each member.");
                    Angles.Import(change);
                }
                break;
            default: throw new Fault("METHOD_NOT_FOUND", "Unknown group method.");
        }
        return p;
    }

    internal static void Parameters(Obj parameters, int units)
    {
        string length = LengthUnit(units);
        if (parameters.Count is 0 or > 128) throw Fault.Invalid("Expected 1..128 numeric parameters.");
        foreach (var key in parameters.Keys)
        {
            Obj.StringValue(key, "parameter", 64);
            var spec = parameters.Map(key);
            spec.Only("value", "unit");
            if (spec.Num("value") == 0) spec["value"] = 0;
            var unit = spec.Str("unit");
            if (unit != length && unit is not ("deg" or "1"))
                throw new Fault("UNIT_MISMATCH", "Parameter does not match drawing units: " + key);
        }
    }

    internal static void Links(Obj p, HashSet<string> ids)
    {
        var seen = new HashSet<(string From, string To, string Kind)>();
        foreach (var link in p.Objects("relations", 0, 512))
        {
            link.Only("from", "to", "kind");
            string from = Id(link, "from"), to = Id(link, "to");
            if (from == to || !ids.Contains(from) || !ids.Contains(to) ||
                !seen.Add((from, to, link.Str("kind", null, 64))))
                throw Fault.Invalid("Relation endpoints must exist, be distinct and unique by kind.");
        }
    }

    internal static void CheckUpdate(Obj p, Obj data)
    {
        if (p.Str("group_etag") != data.Digest()) throw new Fault("STALE_GROUP", "Re-read the group.");
        var old = data.Map("parameters");
        var next = p.Map("parameters");
        if (old.Count != next.Count || old.Keys.Any(k => !next.Has(k) || old.Map(k).Str("unit") != next.Map(k).Str("unit")))
            throw new Fault("UNIT_MISMATCH", "Keep parameter names and units unchanged.");
        var ids = data.Objects("members", 1, MaxMembers).Select(m => m.Str("id")).ToHashSet(StringComparer.Ordinal);
        if (!ids.SetEquals(p.Objects("updates", 1, MaxMembers).Select(m => m.Str("id"))))
            throw new Fault("INCOMPLETE_GROUP", "Provide every member exactly once.");
    }

    internal static bool SameLine(double angle, double dx, double dy, double dz) =>
        Math.Abs(Math.Cos(angle) * dy - Math.Sin(angle) * dx) <= 1e-7 && Math.Abs(dz) <= 1e-7;

    internal static void CheckMember(string groupId, int version, Obj member, Obj marker, string handle, bool sameOwner, Obj actual)
    {
        string id = Id(member, "id");
        if (!sameOwner || member.Str("handle") != handle ||
            marker.Str("group_id") != groupId || marker.Str("id") != id || marker.Str("role") != member.Str("role") ||
            marker.Int("version", 1, int.MaxValue) != version)
            throw new Fault("GROUP_CONFLICT", "Member scope or identity changed.", new Obj { ["id"] = id, ["handle"] = handle });
        var expected = new Obj(member.Map("actual"));
        if (member.Str("etag") != (string)actual["etag"] || expected.Digest() != actual.Digest())
        {
            expected.Remove("etag");
            throw new Fault("GROUP_CHANGED", "Member geometry or style changed.", new Obj
            {
                ["id"] = id,
                ["handle"] = handle,
                ["field"] = expected.Keys.FirstOrDefault(k => !actual.Has(k) ||
                    new Obj { [k] = expected[k] }.Digest() != new Obj { [k] = actual[k] }.Digest()) ?? "etag",
                ["expected"] = expected,
                ["actual"] = actual
            });
        }
    }

    internal static byte[][] Pack(Obj payload) => Encode(new Obj { ["payload"] = payload, ["digest"] = payload.Digest() });

    internal static Obj Open(IEnumerable<byte[]> chunks)
    {
        var envelope = Decode(chunks);
        var payload = envelope.Map("payload");
        if (payload.Digest() != envelope.Str("digest", null, 64))
            throw new Fault("GROUP_CORRUPT", "Group metadata differs from its digest.");
        if (payload.Int("schema_version", 1, int.MaxValue) != GroupData.Schema)
            throw new Fault("GROUP_VERSION", "Unsupported group data version.");
        return payload;
    }

    private static byte[][] Encode(Obj data)
    {
        var bytes = Json.Bytes(data);
        if (bytes.Length > MaxBytes) throw new Fault("GROUP_LIMIT", "Parameter record exceeds 256 KiB.");
        return bytes.Chunk(127).ToArray();
    }

    private static Obj Decode(IEnumerable<byte[]> chunks)
    {
        using var buffer = new MemoryStream();
        foreach (var chunk in chunks)
        {
            if (chunk.Length is 0 or > 127 || buffer.Length + chunk.Length > MaxBytes)
                throw new Fault("GROUP_CORRUPT", "Invalid parameter record length.");
            buffer.Write(chunk);
        }
        try { return Json.Import(JsonSerializer.Deserialize<JsonElement>(buffer.ToArray())); }
        catch (Exception e) when (e is JsonException or Fault) { throw new Fault("GROUP_CORRUPT", "Invalid parameter record."); }
    }
}

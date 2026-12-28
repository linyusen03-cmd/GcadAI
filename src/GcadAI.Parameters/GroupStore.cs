using GcadAI.Operations;
using Gssoft.Gscad.DatabaseServices;
using static GcadAI.Operations.DrawingContext;

namespace GcadAI.Parameters;

internal static class GroupStore
{
    private const string MarkerKey = "GCADAI_MEMBER_V1";
    private static string Key(string id) => "GCADAI_GROUP_V1_" + id.ToUpperInvariant();

    private static Obj Load(DrawingContext c, DBDictionary dict, string key)
    {
        var record = c.Read<Xrecord>(dict.GetAt(key));
        using var data = record.Data;
        if (data == null) throw new Fault("GROUP_CORRUPT", "Empty group data.");
        return GroupData.Open(data.AsArray().Select(v =>
            v.TypeCode == (int)DxfCode.BinaryChunk && v.Value is byte[] chunk ? chunk
                : throw new Fault("GROUP_CORRUPT", "Unexpected group record type.")));
    }

    private static void Write(DrawingContext c, DBDictionary dict, string key, Obj payload, bool create, List<long> created)
    {
        if (dict.Contains(key) == create) throw new Fault("GROUP_CONFLICT", "Metadata record changed.");
        var chunks = GroupData.Pack(payload);
        using var values = new ResultBuffer(chunks.Select(x => new TypedValue((int)DxfCode.BinaryChunk, x)).ToArray());
        if (!create)
        {
            var record = (Xrecord)c.Tx.GetObject(dict.GetAt(key), OpenMode.ForWrite);
            record.Data = values;
            return;
        }
        var added = new Xrecord();
        try
        {
            added.Data = values;
            var target = (DBDictionary)c.Tx.GetObject(dict.ObjectId, OpenMode.ForWrite);
            target.SetAt(key, added);
            c.Tx.AddNewlyCreatedDBObject(added, true);
            created.Add(added.Handle.Value);
        }
        finally { if (added.ObjectId.IsNull) added.Dispose(); }
    }

    internal static void Save(DrawingContext c, Obj data, bool create, List<long> created)
    {
        string groupId = data.Str("group_id");
        foreach (var member in data.Objects("members", 1, GroupData.MaxMembers))
        {
            var entity = c.Find(HandleValue(member.Str("handle"))) ?? throw new Fault("GROUP_MISSING", "New member is missing.");
            if (entity.ExtensionDictionary.IsNull)
            {
                if (!create) throw new Fault("GROUP_MISSING", "Missing member marker.");
                var writable = (Entity)c.Tx.GetObject(entity.ObjectId, OpenMode.ForWrite);
                writable.CreateExtensionDictionary();
                created.Add(writable.ExtensionDictionary.Handle.Value);
            }
            var marker = new Obj
            {
                ["schema_version"] = GroupData.Schema,
                ["group_id"] = groupId,
                ["version"] = data["version"],
                ["id"] = member["id"],
                ["role"] = member["role"]
            };
            Write(c, c.Read<DBDictionary>(entity.ExtensionDictionary), MarkerKey, marker, create, created);
        }
        Write(c, c.Read<DBDictionary>(c.Db.NamedObjectsDictionaryId), Key(groupId), data, create, created);
    }

    // No session cache or soft-pointer-only lookup. Copies may preserve the extension dictionary.
    private static Dictionary<string, (Entity Entity, Obj Marker)> FindMarkers(DrawingContext c, string groupId)
    {
        var found = new Dictionary<string, (Entity Entity, Obj Marker)>(StringComparer.OrdinalIgnoreCase);
        int count = 0;
        var sw = System.Diagnostics.Stopwatch.StartNew();
        foreach (ObjectId blockId in c.Read<BlockTable>(c.Db.BlockTableId))
        {
            if (blockId.IsNull || blockId.IsErased) continue;
            var owner = c.Read<BlockTableRecord>(blockId);
            if (owner.IsFromExternalReference || owner.IsFromOverlayReference || owner.IsDependent || owner.IsUnloaded) continue;
            foreach (ObjectId id in owner)
            {
                if (id.IsNull || id.IsErased) continue;
                if (++count > 250000 || ((count & 127) == 0 && sw.ElapsedMilliseconds > 10000))
                    throw new Fault("SCAN_LIMIT", "Group uniqueness check incomplete.");
                var entity = c.Read<Entity>(id);
                if (entity.ExtensionDictionary.IsNull) continue;
                var dict = c.Read<DBDictionary>(entity.ExtensionDictionary);
                if (!dict.Contains(MarkerKey)) continue;
                var marker = Load(c, dict, MarkerKey);
                if (!StringComparer.OrdinalIgnoreCase.Equals(marker.Str("group_id"), groupId)) continue;
                string key = GroupData.Id(marker, "id");
                if (!found.TryAdd(key, (entity, marker)))
                    throw new Fault("GROUP_CONFLICT", "Duplicate member marker.", new Obj
                    {
                        ["id"] = key,
                        ["handles"] = new[] { Hex(found[key].Entity.Handle), Hex(entity.Handle) }
                    });
            }
        }
        return found;
    }

    internal static bool Absent(DrawingContext c, string groupId) =>
        !c.Read<DBDictionary>(c.Db.NamedObjectsDictionaryId).Contains(Key(groupId)) && FindMarkers(c, groupId).Count == 0;

    internal static Obj SnapshotOf(DrawingContext c, Entity entity)
    {
        var actual = Snapshot.EntityData(c, entity);
        if (entity is Dimension dim)
        {
            if (actual.Get("measurement") is not double measured || !double.IsFinite(measured))
                throw new Fault("VERIFY_FAILED", "Missing native dimension measurement.");
            actual["normal"] = Coordinates.XYZ(dim.Normal);
            actual["dim_scale"] = dim.Dimscale;
            actual["dim_lfac"] = dim.Dimlfac;
            actual["text_rotation"] = dim.TextRotation * Angles.Degrees;
        }
        Angles.Export(actual);
        // Persist plain JSON values with consistent integer/double typing before hashing.
        return Json.Import(Json.Export(actual));
    }

#if GCADAI_CONTROLLED
    internal static SortedDictionary<string, string> Digests(DrawingContext c)
    {
        var result = new SortedDictionary<string, string>(StringComparer.Ordinal);
        var nod = c.Read<DBDictionary>(c.Db.NamedObjectsDictionaryId);
        foreach (DBDictionaryEntry item in nod)
        {
            if (!item.Key.StartsWith("GCADAI_GROUP_V1_", StringComparison.OrdinalIgnoreCase)) continue;
            string id = GroupData.Id(Load(c, nod, item.Key), "group_id");
            if (Key(id) != item.Key || result.Count >= 128 || !result.TryAdd(id, Read(c, id).Digest()))
                throw new Fault("GROUP_CONFLICT", "Unverified group index or more than 128 groups.");
        }
        return result;
    }
#endif

    internal static Obj Read(DrawingContext c, string groupId)
    {
        var nod = c.Read<DBDictionary>(c.Db.NamedObjectsDictionaryId);
        if (!nod.Contains(Key(groupId)))
            throw new Fault(FindMarkers(c, groupId).Count == 0 ? "GROUP_NOT_FOUND" : "GROUP_CONFLICT", "Missing group record.");
        var data = Load(c, nod, Key(groupId));
        if (GroupData.Id(data, "group_id") != groupId || data.Str("space") != c.Space)
            throw new Fault("GROUP_CONFLICT", "Group ID or space mismatch.");
        int version = data.Int("version", 1, int.MaxValue);
        int units = data.Int("insunits", 1, 255);
        if (units != (int)c.Db.Insunits) throw new Fault("UNIT_MISMATCH", "Drawing units changed.");
        GroupData.Parameters(data.Map("parameters"), units);
        var found = FindMarkers(c, groupId);
        var ids = new HashSet<string>(StringComparer.Ordinal);
        foreach (var member in data.Objects("members", 1, GroupData.MaxMembers))
        {
            string id = GroupData.Id(member, "id");
            if (!ids.Add(id) || !found.Remove(id, out var match))
                throw new Fault("GROUP_MISSING", "Missing group member: " + id, new Obj { ["id"] = id, ["handle"] = member["handle"] });
            var e = match.Entity;
            var marker = match.Marker;
            var actual = SnapshotOf(c, e);
            GroupData.CheckMember(groupId, version, member, marker, Hex(e.Handle), e.OwnerId == c.Owner.ObjectId, actual);
            member["actual"] = actual;
        }
        if (found.Count != 0) throw new Fault("GROUP_CONFLICT", "Unregistered group members.", new Obj { ["ids"] = found.Keys.ToArray() });
        GroupData.Links(data, ids);
        return data;
    }
}

using System.Text.Json;
using GcadAI.Operations;
using GcadAI.Parameters;

int checks = 0;
void Require(bool valid, string test)
{
    if (!valid) throw new InvalidOperationException(test);
    checks++;
}
void Reject(Action action, string kind)
{
    try { action(); }
    catch (Fault f) when (f.Kind == kind) { checks++; return; }
    throw new InvalidOperationException("Expected " + kind);
}
void Test(JsonElement sample)
{
    var create = GroupData.Parse("create_group", sample.GetProperty("create"));
    var update = GroupData.Parse("update_group", sample.GetProperty("update"));
    var members = create.Objects("members");
    var data = new Obj
    {
        ["schema_version"] = 1, ["version"] = 1, ["group_id"] = create["group_id"],
        ["parameters"] = create["parameters"], ["relations"] = create["relations"],
        ["members"] = members.Select((m, i) => (object)new Obj
        {
            ["id"] = m["id"], ["role"] = m["role"], ["handle"] = (i + 16).ToString("X"),
            ["actual"] = new Obj(m.Map("entity")) { ["etag"] = "old" }, ["etag"] = "old"
        }).ToList()
    };
    var chunks = GroupData.Pack(data);
    Require(chunks.Length > 1 && chunks.All(x => x.Length <= 127), "binary chunk boundary");
    var old = GroupData.Open(chunks);
    Require(old.Digest() == data.Digest(), "record round trip");
    Reject(() => GroupData.Open(chunks.SkipLast(1)), "GROUP_CORRUPT");
    Reject(() => GroupData.CheckUpdate(update, old), "STALE_GROUP");
    update["group_etag"] = old.Digest();
    GroupData.CheckUpdate(update, old);
    Require(create.Str("document_id") != update.Str("document_id"), "new session identifiers");
    var one = old.Objects("members")[0];
    var marker = new Obj { ["version"] = 1, ["id"] = one["id"], ["role"] = one["role"], ["group_id"] = old["group_id"] };
    void Read(Obj actual, string handle = "10") =>
        GroupData.CheckMember(old.Str("group_id"), 1, one, marker, handle, true, actual);
    var original = one.Map("actual");
    Read(original);
    Reject(() => Read(original, "FF"), "GROUP_CONFLICT");
    Reject(() => Read(new Obj(original) { ["layer"] = "手改" }), "GROUP_CHANGED");
    Reject(() => Read(new Obj(original) { ["end"] = new[] { 1, 2, 3 } }), "GROUP_CHANGED");
    Require(old.Digest() == data.Digest(), "failure preserves evidence");
    var partial = new Obj(update) { ["updates"] = update.List("updates").Skip(1).ToList() };
    Reject(() => GroupData.CheckUpdate(partial, old), "INCOMPLETE_GROUP");
    var actions = update.Objects("updates").ToDictionary(u => u.Str("id"), u => u.Map("set"));
    Require(actions.Count == 4 && members.Length == 4, "four targets");
    var left = actions["p1"]; var right = actions["p2"]; var beam = actions["b1"]; var dimension = actions["d1"];
    Require(left.List("end").SequenceEqual(beam.List("start")) && right.List("end").SequenceEqual(beam.List("end")), "beam endpoints");
    Require(left.List("start").SequenceEqual(dimension.List("start")) && right.List("start").SequenceEqual(dimension.List("end")), "dimension anchors");
    Require((long)dimension.List("end")[0] - (long)dimension.List("start")[0] == 6000 &&
        update.Map("parameters").Map("span").Num("value") == 6000 && create.Map("parameters").Map("span").Num("value") == 5000, "5000 to 6000");
    var next = GroupData.Open(chunks);
    foreach (var row in next.Objects("members"))
        foreach (var field in actions[row.Str("id")]) row.Map("actual")[field.Key] = field.Value;
    next["version"] = 2;
    next["parameters"] = update["parameters"];
    Require(GroupData.Open(GroupData.Pack(next)).Digest() != old.Digest(), "new fingerprint");
    Reject(() => GroupData.CheckUpdate(update, next), "STALE_GROUP");
    Require(GroupData.Open(chunks).Digest() == old.Digest(), "original record still recoverable");
    create.Map("parameters").Map("span")["unit"] = "m";
    Reject(() => GroupData.Parse("create_group", Json.Export(create)), "UNIT_MISMATCH");
    create.Map("parameters").Map("span")["unit"] = "mm";
    members[1]["id"] = "P1";
    Reject(() => GroupData.Parse("create_group", Json.Export(create)), "GROUP_CONFLICT");
    members[1]["id"] = "p2";
    create.Objects("relations")[0]["to"] = "missing";
    Reject(() => GroupData.Parse("create_group", Json.Export(create)), "INVALID_PARAMS");
}

var input = JsonSerializer.Deserialize<JsonElement>(Console.In.ReadToEnd());
if (input.GetArrayLength() != 2) throw new InvalidOperationException("Pipe frame.py into this program.");
foreach (var sample in input.EnumerateArray()) Test(sample);
Require(GroupData.SameLine(0, 2500, 0, 0) && !GroupData.SameLine(0, 2500, 0.01, 0), "dimension line offset");
Require(GroupData.SameLine(Math.PI / 2, 0, 2500, 0) && !GroupData.SameLine(Math.PI / 2, 0, 2500, 1), "rotated line elevation");
Reject(() => GroupData.Open(GroupData.Pack(new Obj { ["schema_version"] = 2 })), "GROUP_VERSION");
Reject(() => GroupData.Open([new byte[128]]), "GROUP_CORRUPT");
Reject(() => GroupData.Pack(new Obj { ["text"] = new string('x', 270000) }), "GROUP_LIMIT");
Console.WriteLine($"PASS {checks} offline checks. Two synthetic frames. No CAD runtime or DWG.");

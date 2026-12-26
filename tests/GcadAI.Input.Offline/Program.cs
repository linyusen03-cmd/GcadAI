using System.Text.Json;
using GcadAI.Input;

int passed = 0;
void Assert(bool condition, string name)
{
    if (!condition) throw new InvalidOperationException(name);
    passed++;
}
void Reject(string code, Action action)
{
    try { action(); }
    catch (InputFault f) when (f.Code == code) { passed++; return; }
    throw new InvalidOperationException("Expected " + code);
}
InputSpec Spec(string kind, string options) => new(kind, JsonSerializer.Deserialize<JsonElement>(options));
JsonElement Prompt(string kind, string options, object? answer = null) =>
    InputSession.Run(Spec(kind, options), (_, _, _) => answer, () => { }, TimeProvider.System);
Assert(Prompt("point", """{"default":[34500000,1400000,2]}""").GetProperty("value")[2].GetDouble() == 2, "WCS default");
var two = InputSession.Run(Spec("two_points", """{"default":[[0,0,0],[2,1,0]],"second_message":"点选第二柱脚"}"""),
    (index, first, _) =>
    {
        if (index == 0) return new double[] { 1, 2, 3 };
        Assert(first!.SequenceEqual(new double[] {1,2,3}), "first used as base");
        return null;
    }, () => { }, TimeProvider.System);
Assert(two.GetProperty("used_default").GetBoolean() && two.GetProperty("value")[1][0].GetDouble() == 2, "partial default");
Assert(Prompt("angle", """{"min":45,"max":90}""", InputSession.Degrees(Math.PI/2)).GetProperty("value").GetDouble() == 90, "angle");
Assert(Prompt("distance", """{"default":1.25}""").GetProperty("unit").GetString() == "drawing_units", "distance");
Assert(Prompt("integer", """{"default":-3,"min":-3,"max":7}""").GetProperty("value").GetInt32() == -3, "integer");
Assert(Prompt("real", """{"default":-0.002}""").GetProperty("value").GetDouble() == -0.002, "negative real");
Assert(Prompt("string", "{}", "插入点 甲").GetProperty("value").GetString() == "插入点 甲", "Chinese");
Assert(Prompt("keyword", """{"keywords":["左","右"],"default":"右"}""").GetProperty("value").GetString() == "右", "keyword");
Assert(Prompt("keyword", """{"keywords":["Left","Right"]}""", "LEFT").GetProperty("value").GetString() == "Left", "keyword casing");
Assert(Prompt("entity", "{}", "A").GetProperty("value").GetString() == "A", "entity");
Assert(Prompt("selection", """{"min":2,"max":2}""", new[] {"F","17"}).GetProperty("count").GetInt32() == 2, "count");
Reject("INPUT_REQUIRED", () => Prompt("point", "{}"));
Reject("OUT_OF_RANGE", () => Prompt("integer", """{"max":10}""", 11));
Reject("OUT_OF_RANGE", () => Prompt("real", "{}", double.NaN));
Reject("OUT_OF_RANGE", () => Prompt("distance", "{}", -1d));
Reject("OUT_OF_RANGE", () => Prompt("string", """{"allow_spaces":false}""", "A B"));
Reject("OUT_OF_RANGE", () => Prompt("string", """{"max_length":1}""", "工程"));
Reject("OUT_OF_RANGE", () => Prompt("selection", "{}", new[] {"B","B"}));
Reject("OUT_OF_RANGE", () => Prompt("selection", """{"min":3}""", new[] {"A","B"}));
foreach (var (kind, options) in new[]
{
    ("unknown", "{}"), ("real", """{"min":1,"max":0}"""), ("entity", """{"default":"7"}"""),
    ("integer", """{"default":0.5}"""), ("point", """{"default":[1,2]}"""),
    ("two_points", """{"default":[[1,2,3]]}"""), ("string", """{"message":"abc\nxyz"}"""),
    ("keyword", """{"keywords":["A","a"]}"""), ("keyword", """{"keywords":["A","B"],"default":"C"}"""),
    ("selection", """{"max":10001}"""), ("angle", """{"default":361}"""), ("angle", """{"min":-1}"""),
    ("point", """{"timeout_ms":0}"""), ("real", """{"min":0,"min":0}"""), ("real", """{"base":[0,0,0]}""")
}) Reject("INVALID_PARAMS", () => Spec(kind, options));

var spec = Spec("two_points", """{"timeout_ms":100,"default":[[0,0,0],[1,1,1]]}""");
var time = new Clock();
int calls = 0;
Reject("TIMEOUT", () => InputSession.Run(spec, (_, _, _) =>
{
    calls++; time.Advance(100); return new double[] {0,0,0};
}, () => { }, time));
Assert(calls == 1, "late first reply cannot start second prompt");
Reject("TIMEOUT", () => InputSession.Run(spec, (_, _, _) =>
{
    time.Advance(55); return null;
}, () => { }, time));
Reject("CANCELLED", () => InputSession.Run(spec, (index, _, _) =>
    index == 0 ? null : throw new InputFault("CANCELLED", "Esc"), () => { }, time));
bool processed = false;
Reject("TIMEOUT", () => InputSession.Run(Spec("entity", """{"timeout_ms":1}"""),
    (_, _, guard) => { time.Advance(3); guard(); processed = true; return "A"; }, () => { }, time));
Assert(!processed, "do not read late selection");
int checks = 0;
try
{
    InputSession.Run(spec, (_, _, _) => null, () =>
    {
        if (++checks == 2) throw new OperationCanceledException("Host invalidated this document");
    }, time);
    throw new InvalidOperationException("Expected host exception");
}
catch (OperationCanceledException) { Assert(checks == 2, "host cancellation propagated"); }
Console.WriteLine($"PASS {passed} input tests. Native editor not invoked.");

sealed class Clock : TimeProvider
{
    private long now;
    public override long TimestampFrequency => 1000;
    public override long GetTimestamp() => now;
    public void Advance(int ms) => now += ms;
}

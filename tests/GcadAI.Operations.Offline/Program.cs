using GcadAI.Operations;
using System.Text.Json;

int passed = 0;
void Assert(bool ok, string test)
{
    if (!ok) throw new InvalidOperationException(test);
    passed++;
}
void Reject(Action action, string code)
{
    try { action(); }
    catch (Fault e) when (e.Kind == code) { passed++; return; }
    throw new InvalidOperationException("Expected " + code);
}

static JsonElement Parse(string text) => JsonSerializer.Deserialize<JsonElement>(text);
static Obj Data(string text) => Json.Import(Parse(text));
const string header = """{"document_id":"d","space":"Model","if_revision":0,"expected_insunits":4,""";
JsonElement BatchOf(int n, bool blocks) => JsonSerializer.SerializeToElement(new
{
    document_id = "d", space = "Model", if_revision = 0, expected_insunits = 4,
    entities = Enumerable.Range(0, n).Select(i => new { type = blocks ? (i % 2 == 0 ? "INSERT" : "blockreference") : "Line" })
});
Assert(WriteArguments.Parse(WriteArguments.Create, BatchOf(1000, true)).Objects("entities").Length == 1000,
    "block policy includes the measured baseline");
Reject(() => WriteArguments.Parse(WriteArguments.Create, BatchOf(1001, true)), "BATCH_LIMIT");
Reject(() => WriteArguments.Parse(WriteArguments.Create, BatchOf(10000, true)), "BATCH_LIMIT");
Assert(WriteArguments.Parse(WriteArguments.Create, BatchOf(20000, false)).Objects("entities").Length == 20000,
    "unrelated geometry is not limited by block count");
var copies = new BlockBudget();
copies.Include(1, 2);
copies.Include(999, 1998);
Reject(() => copies.Include(1, 0), "BATCH_LIMIT");
var attributes = new BlockBudget();
attributes.Include(10, 2000);
Reject(() => attributes.Include(1, 1), "BATCH_LIMIT");
Reject(() => new BlockBudget().Include(1001, 0), "BATCH_LIMIT");
var create = Parse(header + """
"entities":[{"type":"Arc","start_angle":90,"end_angle":270},{"type":"Hatch","pattern_angle":45},
{"type":"BlockReference","rotation":90,"attributes":{"angle":"用户文本","rotation":"标签"}}]}
""");
var rows = WriteArguments.Parse(WriteArguments.Create, create).Objects("entities");
Assert(rows[0].Num("start_angle") == Math.PI / 2 && rows[0].Num("end_angle") == 1.5 * Math.PI, "arc");
Assert(rows[1].Num("pattern_angle") == Math.PI / 4, "hatch");
Assert(rows[2].Num("rotation") == Math.PI / 2 && rows[2].Map("attributes").Str("rotation") == "标签", "attribute tags");
Angles.Export(rows[0]);
Assert(rows[0].Num("start_angle") == 90 && rows[0].Num("end_angle") == 270, "preview in degrees");
Assert(create.GetProperty("entities")[2].GetProperty("rotation").GetInt32() == 90, "frozen input");
var update = WriteArguments.Parse(WriteArguments.Update, Parse(header + """
"updates":[{"handle":"A","etag":"abc","set":{"rotation":180}}]}
"""));
Assert(update.Objects("updates")[0].Map("set").Num("rotation") == Math.PI, "edit rotation");
var op = WriteArguments.Parse(WriteArguments.Update, Parse(header + """
"operations":[{"op":"rotate","angle":-90},{"op":"array_polar","count":5,"targets":[{}],"angle":360}]}
""")).Objects("operations");
Assert(op[0].Num("angle") == -Math.PI / 2 && op[1].Num("angle") == Math.Tau, "signed rotation");
var dim = new Obj {["type"]="LineAngularDimension2",["measurement"]=Math.PI};
Angles.Export(dim);
Assert(dim.Num("measurement") == 180, "angular measurement");
dim["type"] = "AlignedDimension";
Angles.Export(dim);
Assert(dim.Num("measurement") == 180, "linear measurement");
foreach (var name in new[] {"delete","explode","xref_attach","xref_bind","block_redefine","dynamic_set","layer_delete","zoom_all","pick_selection","table_edit","unknown"})
    Reject(() => WriteArguments.Parse(WriteArguments.Update, Parse(header + "\"operations\":[{\"op\":\"" + name + "\"}]}")), "UNSUPPORTED_OPERATION");
foreach (var tail in new[] { "\"updates\":[]}", "\"dry_run\":false,\"updates\":[{}]}", "\"operations\":[],\"updates\":[{}]}", "\"if_revision\":1,\"updates\":[{}]}" })
    Reject(() => WriteArguments.Parse(WriteArguments.Update, Parse(header + tail)), "INVALID_PARAMS");
foreach (var input in new[] { """{"a":1e600}""", """{"a":null}""", """{"a":2,"a":3}""" })
    Reject(() => Data(input), "INVALID_PARAMS");
Reject(() => WriteArguments.Parse(WriteArguments.Create, Parse("""{"entities":[{}]}""")), "INVALID_PARAMS");
Reject(() => WriteArguments.Parse(WriteArguments.Create, Parse(header.Replace(":4,",":0,") + "\"entities\":[{}]}")), "INVALID_PARAMS");
Assert(Data("""{"a":1,"b":{"x":2,"y":"中文"}}""").Digest() == Data("""{"b":{"y":"中文","x":2},"a":1}""").Digest(), "canonical nested object");
Assert(Data("""{"p":[1,2]}""").Digest() != Data("""{"p":[2,1]}""").Digest(), "ordered arrays");
Assert(OffsetLimits.Radius(10, -9) == 1, "offset");
foreach (var distance in new[] {-10d, -11d, -9.999999999, 0d, double.NaN})
    Reject(() => OffsetLimits.Radius(10, distance), "INVALID_PARAMS");
var stats = new Measurements(Data("""{"field":"measurement","range":[0,90],"sample_limit":1}"""));
stats.Add(10, 90); stats.Add(11, 135); stats.Add(12, null); stats.Add(13, double.NaN);
var result = stats.Finish();
Assert(result.Num("valid") == 2 && result.Num("missing") == 2 && result.Num("outside") == 1 && result.Num("omitted") == 2, "exceptions");
Assert(result.Num("mean") == 112.5 && result.Num("sum") == 225, "summary");
var sum = new Measurements(Data("""{"field":"length"}"""));
sum.Add(1, 1e16); sum.Add(2, 1); sum.Add(3, 1);
Assert((double)sum.Finish()["sum"] == 10000000000000002d, "compensation");
Assert(WriteArguments.ArrayCount(Data("""{"op":"array_rect","rows":100,"columns":50,"targets":[{},{}]}""")) == 5000, "array boundary");
Reject(() => WriteArguments.ArrayCount(Data("""{"op":"array_rect","rows":10000,"columns":10000,"targets":[{}]}""")), "BATCH_LIMIT");
Reject(() => WriteArguments.ArrayCount(Data("""{"op":"array_polar","count":5001,"targets":[{},{}]}""")), "BATCH_LIMIT");
Reject(() => WriteArguments.ArrayCount(Data("""{"op":"array_rect","rows":1,"columns":1,"targets":[{}]}""")), "BATCH_LIMIT");
var crossing = new Window2(Data("""{"window":[0,0,1,1],"window_mode":"crossing"}"""));
var within = new Window2(Data("""{"window":[0,0,1,1],"window_mode":"within"}"""));
Assert(crossing.Enclosure(1.01, 0, 2, 1) == false, "disjoint annotation");
Assert(within.Enclosure(0, 0.2, 1, 0.9) == true, "whole annotation");
Assert(crossing.Enclosure(-1, -1, 2, 2) == null, "window wholly within text box does not prove contact");
Assert(crossing.Enclosure(1, 0, 2, 2) == null, "touching glyph box cannot prove contact");
Assert(within.Enclosure(2, 0, 0, 1) == null, "invalid extents cannot prove contact");
Assert(!crossing.Line(-1,0.9,0.9,2), "diagonal extents overlap without a crossing");
Assert(crossing.Line(-1,0.5,2,0.5) && !within.Line(-1,0.5,2,0.5), "crossing vs within");
Assert(crossing.Line(-1,1,1,-1) && within.Line(0,0,1,1), "inclusive corner");
Assert(!crossing.Arc(0,0,1.5,0,Math.PI/2), "quarter arc extents overlap without intersection");
Assert(!crossing.Arc(0.5,0.5,2,0,Math.Tau), "window inside empty ring");
Assert(crossing.Arc(2,0.5,1,0,Math.Tau), "tangent circle");
Assert(crossing.Arc(0.5,-1,1.1,0,Math.PI), "arc with outside endpoints");
Assert(!crossing.Arc(0.5,-1,1.1,0,-Math.PI), "opposite sweep");
Assert(!within.Arc(0.5,0.95,0.25,0,Math.PI), "interior extrema outside");
Assert(within.Arc(0.5,0.95,0.25,0,-Math.PI), "negative sweep within");
Assert(crossing.Arc(-1,0.5,1,1.5*Math.PI,Math.PI), "wraparound");
var large = new Window2(Data("""{"window":[34500000,1200000,34500001,1200001],"window_mode":"within"}"""));
Assert(large.Arc(34500000.5,1200000.5,0.5,0,Math.Tau), "large coordinates");
Reject(() => new Window2(Data("""{"window":[0,0,0,1],"window_mode":"crossing"}""")), "INVALID_PARAMS");
var layers = WriteArguments.Parse("create_layers_batch", Parse(header + """
"new_layers":[{"name":"结构","color_index":4}]}
"""));
Assert(layers.Objects("new_layers")[0].Str("name") == "结构", "layer envelope");
Reject(() => WriteArguments.Parse("create_layers_batch", Parse(header + """
"new_layers":[{"name":"A"}],"updates":[]}
""")), "INVALID_PARAMS");
var isolate = header + """
"path":["1A","BC"],"new_names":["A_copy","B_copy"],"impact_etag":"stamp","updates":[{"handle":"A","etag":"before","set":{"rotation":90}}]}
""";
var nested = WriteArguments.Parse("isolate_block", Parse(isolate));
Assert(nested.Objects("updates")[0].Map("set").Num("rotation") == Math.PI/2, "isolated member angle");
foreach (var invalid in new[]
{
    isolate.Replace("B_copy", "a_copy"),
    isolate.Replace(",\"B_copy\"", ""),
    isolate.Replace("\"impact_etag\":\"stamp\",", ""),
    isolate.Replace("\"rotation\":90", "\"style_from\":{}"),
    isolate.Replace("\"path\"", "\"shared\":true,\"path\"")
})
    Reject(() => WriteArguments.Parse("isolate_block", Parse(invalid)), "INVALID_PARAMS");
Reject(() => WriteArguments.Parse("edit_shared_block", Parse(isolate)), "METHOD_NOT_FOUND");
// E02. Exercise the same argument and original-value policy as the native writer.
const string originalLayer = """
{"name":"M2_E02","handle":"1A","current":false,"locked":false,"frozen":false,"off":false,"hidden":false,
 "dependent":false,"plottable":true,"color_index":7,"color_method":"ByAci","lineweight":-3,"description":"","linetype":"Continuous"}
""";
static Obj LayerEdit(string fields, string prior = originalLayer, string name = "M2_E02", string handle = "1A") =>
    new() { ["name"] = name, ["handle"] = handle, ["before"] = Data(prior), ["set"] = Data(fields) };

static Obj LayerRequest(params Obj[] edits)
{
    var args = Data(header + "\"layer_updates\":[]}");
    args["layer_updates"] = edits;
    return WriteArguments.Parse(LayerChanges.Method, Json.Export(args));
}

const string styleEdit = """{"color_index":3,"lineweight":25,"linetype":"DASHED","plottable":false}""";
var validated = LayerRequest(LayerEdit(styleEdit)).Objects("layer_updates")[0];
var live = Data(originalLayer);
var styled = LayerChanges.Expect(live, validated);
Assert(styled.Int("color_index", 1, 255) == 3 && styled.Int("lineweight", -3, 211) == 25 &&
    !styled.Bool("plottable") && styled.Str("linetype") == "DASHED", "layer style expected state");
Assert(live.Digest() == Data(originalLayer).Digest(), "layer expected state does not mutate input");
var hiddenByOff = LayerChanges.Expect(live, LayerRequest(LayerEdit("""{"off":true}""")).Objects("layer_updates")[0]);
Assert(hiddenByOff.Bool("off"), "explicit off");
string oldOff = Json.Export(hiddenByOff).GetRawText();
var reopened = LayerChanges.Expect(hiddenByOff, LayerRequest(LayerEdit("""{"off":false}""", oldOff)).Objects("layer_updates")[0]);
Assert(reopened.Digest() == live.Digest(), "off then on preserves original values");
Reject(() => LayerRequest(LayerEdit(styleEdit, oldOff)), "PROTECTED_LAYER");
Reject(() => LayerChanges.Expect(live, LayerEdit("""{"off":false}""")), "INVALID_PARAMS");
Reject(() => LayerRequest(LayerEdit(styleEdit), LayerEdit(styleEdit)), "INVALID_PARAMS");
Reject(() => LayerRequest(LayerEdit(styleEdit, handle: "2B")), "STALE_LAYER");
Reject(() => LayerRequest(LayerEdit(styleEdit, name: "other")), "STALE_LAYER");
Reject(() => LayerChanges.Expect(new Obj(live) { ["description"] = "手改" }, validated), "STALE_LAYER");
Reject(() => LayerChanges.Expect(new Obj(live) { ["off"] = true }, validated), "STALE_LAYER");
Reject(() => LayerRequest(LayerEdit(styleEdit, "{}")), "INVALID_PARAMS");
foreach (var key in new[] { "locked", "frozen", "dependent", "hidden", "current" })
{
    var protectedLayer = new Obj(live) { [key] = true };
    Reject(() => LayerRequest(LayerEdit(styleEdit, Json.Export(protectedLayer).GetRawText())), "PROTECTED_LAYER");
    Reject(() => LayerChanges.Expect(protectedLayer, validated), "PROTECTED_LAYER");
}
foreach (var reserved in new[] { "0", "Defpoints", "DEFPOINTS", "xref|foo", "*reserved" })
    Reject(() => LayerRequest(LayerEdit(styleEdit, originalLayer.Replace("M2_E02", reserved), reserved)), "PROTECTED_LAYER");
foreach (var bad in new[]
{
    "{}", """{"locked":false}""", """{"frozen":false}""", """{"hidden":false}""", """{"name":"new"}""",
    """{"off":true,"lineweight":15}""", """{"off":false,"plottable":false}""",
    """{"lineweight":-1}""", """{"lineweight":-2}""", """{"linetype":"ByBlock"}""",
    """{"linetype":"BYLAYER"}""", """{"linetype":"xref|dashed"}""",
    """{"color_index":0}""", """{"color_index":256}""", """{"off":"false"}""", """{"plottable":1}"""
}) Reject(() => LayerRequest(LayerEdit(bad)), "INVALID_PARAMS");
Console.WriteLine($"PASS {passed} offline checks. No CAD runtime.");

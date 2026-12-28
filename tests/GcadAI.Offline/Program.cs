using System.Text;
using System.Text.Json;
using GcadAI.Core;
using GcadAI.Protocol;

namespace GcadAI.Tests;

internal static class Program
{
    private static readonly Identity Host = new("session", 123, [@"C:\测试\rack-demo.dwg"]);
    private static readonly Target Target = new(Host.SessionId, "doc1", Host.TestPaths[0], "model", 1);
    private static readonly DrawingState State = new(Host.SessionId, "doc1", Host.TestPaths[0],
        true, true, false, true, 1, 0, "", 5, "mm", 0, 1);
    private static readonly Operation[] Rack = [
        new("p1", "line", "0", [0,0,0], [0,2000,0]),
        new("p2", "line", "0", [5000,0,0], [5000,3000,0]),
        new("b1", "line", "0", [0,2000,0], [5000,3000,0]),
        new("d1", "dimAligned", "0", A: [0,0,0], B: [5000,0,0], LinePoint: [2500,-500,0],
            Style: "ISO-25", Scale: 50)
    ];
    private static readonly Request Write = new(2, "w1", "apply", Target, new("WCS", "mm", "deg"), Rack, "v1");
    private static int _passed;
    private static int _failed;

    private static void Check(bool value, string reason = "assertion failed")
    {
        if (!value) throw new InvalidOperationException(reason);
    }

    private static void Test(string name, Action test)
    {
        try { test(); _passed++; Console.WriteLine($"PASS {name}"); }
        catch (Exception e) { _failed++; Console.Error.WriteLine($"FAIL {name} {e}"); }
    }

    private static void Expect(string code, Action test)
    {
        try { test(); }
        catch (Rejection e) when (e.Code == code) { return; }
        throw new InvalidOperationException($"Expected {code}");
    }

    private static Response Run(MemoryDrawing drawing, Request? request = null, Broker? broker = null)
    {
        broker ??= new Broker(Host);
        var task = broker.Submit(request ?? Write);
        broker.Pending?.Run(j => Batch.Apply(drawing, j), _ => { });
        return task.GetAwaiter().GetResult();
    }

    public static async Task<int> Main(string[] args)
    {
        if (args is ["--serve"])
        {
            await OfflineServer.RunAsync();
            return 0;
        }
        Console.WriteLine($"Host-free runner .NET {Environment.Version}, x64={Environment.Is64BitProcess}");
        Test("package/PE references commands and undo markers", PluginMetadata.Inspect);
        Test("package/detect host API stubs", HostCompatibility.Inspect);
        Test("protocol/parse example requests", () =>
        {
            foreach (var path in Directory.GetFiles("examples/json", "*.json"))
                Wire.Parse(File.ReadAllBytes(path));
        });
        ProtocolTests();
        HostTests();
        CrossDocumentTests();
        MethodTests();
        BatchTests();
        UndoTests();
        BrokerTests();
        Console.WriteLine($"C# offline: {_passed} passed, {_failed} failed");
        return _failed == 0 ? 0 : 1;
    }

    private static void ProtocolTests()
    {
        static Request Parse(string s) => Wire.Parse(Encoding.UTF8.GetBytes(s));
        static Request Body(string op) => Parse("""{"version":2,"action":"validate","requestId":"r","target":{"sessionId":"s","documentId":"d","expectedPath":"C:\\a.dwg","space":"model","activationId":1},"coordinates":{"unit":"mm","frame":"WCS","angleUnit":"deg"},"operations":[""" + op + "]}");
        const string line = """{"id":"x","op":"line","layer":"0","start":[1,2,0],"end":[4,7,0]}""";
        Test("protocol/valid line", () => Check(Body(line).Operations!.Single().End![0] == 4));
        Test("protocol/unknown op", () => Expect("UNSUPPORTED", () => Body(line.Replace("line", "delete"))));
        Test("protocol/duplicate id", () => Expect("BAD_OPERATION", () => Body(line + "," + line)));
        Test("protocol/duplicate key", () => Expect("BAD_REQUEST", () => Parse("""{"version":1,"version":2}""")));
        Test("protocol/no null operation", () => Expect("BAD_REQUEST", () => Body("null")));
        Test("protocol/reject degenerate", () => Expect("BAD_GEOMETRY", () => Body(line.Replace("4,7", "1,2"))));
        Test("protocol/reject out of plane", () => Expect("BAD_GEOMETRY", () => Body(line.Replace("4,7,0", "4,7,1"))));
        Test("protocol/reject overflow", () => Expect("BAD_GEOMETRY", () => Body(line.Replace("4,7", "1e500,7"))));
        Test("protocol/limit", () => Expect("BATCH_LIMIT", () => Body(string.Join(',', Enumerable.Repeat(line, 33)))));
        Test("protocol/no command injection", () => Expect("UNSUPPORTED", () =>
            Parse("""{"version":2,"requestId":"r","action":"command"}""")));
        Test("protocol/no irrelevant op fields", () => Expect("BAD_GEOMETRY",
            () => Body(line.Replace("}", ""","handle":"10"}"""))));
        Test("protocol/no invalid versions", () => Expect("BAD_VERSION", () =>
            Parse("""{"version":0,"requestId":"r","action":"status"}""")));
        Test("protocol/non-finite reply isolated", () =>
        {
            var raw = PipeServer.Encode(Host, Write, Host.Reply(Write, new { n = double.NaN }, committed: true));
            using var json = JsonDocument.Parse(raw);
            Check(json.RootElement.GetProperty("code").GetString() == "ENCODING_FAILED"
                && json.RootElement.GetProperty("committed").GetBoolean());
        });
        Test("protocol/oversized response bounded", () =>
        {
            var raw = PipeServer.Encode(Host, Write, Host.Reply(Write, new string('X', Wire.MaxBytes)));
            using var json = JsonDocument.Parse(raw);
            Check(json.RootElement.GetProperty("code").GetString() == "RESULT_LIMIT" && raw.Length < 2048);
        });
    }

    private static void CrossDocumentTests()
    {
        Test("v2/reject v1 and unpinned requests", () =>
        {
            static Request Parse(string v) => Wire.Parse(Encoding.UTF8.GetBytes(v));
            Expect("BAD_VERSION", () => Parse("""{"version":1,"requestId":"old","action":"status"}"""));
            const string read = """{"version":2,"requestId":"id","action":"query","target":{"sessionId":"s","documentId":"d","expectedPath":"C:\\test.dwg","space":"model"}}""";
            Expect("BAD_TARGET", () => Parse(read));
            Expect("BAD_TARGET", () => Parse(read.Replace("\"space\"", "\"activationId\":0,\"space\"")));
            Check(Parse(read.Replace("\"space\"", "\"activationId\":2,\"space\"")).Target!.ActivationId == 2);
        });
        Test("mdi/listing and duplicate activation do not rotate a lease", () =>
        {
            var a = new object();
            var b = new object();
            int reset = 0;
            var map = new DocumentRegistry<object>(() => reset++);
            var entry = map.Observe(a, @"C:\A\same.dwg");
            long activation = entry.Activation;
            entry.Revision = 7;
            map.Reconcile([a, b], a);
            map.Activate(a);
            map.Leave(b);
            Check(map.Open(b).Id != entry.Id && map.Open(b).Activation == 0 && map.Open(a).Revision == 7);
            Check(map.IsActive(a) && activation == entry.Activation && reset == 0);
        });
        Test("mdi/A-B-A first submission rejects fresh even without geometry changes", () =>
        {
            var a = new object();
            var b = new object();
            var plans = new Plans(TimeProvider.System);
            var registry = new DocumentRegistry<object>(plans.Clear);
            var entry = registry.Observe(a, Host.TestPaths[0]);
            var first = Target with { DocumentId = entry.Id, ActivationId = entry.Activation };
            var write = Write with { Target = first };
            string id = plans.Issue(write with { RequestId = "prior" }, 0);
            registry.Leave(a);
            registry.Activate(b);
            var current = registry.Observe(a, first.ExpectedPath);
            var state = State with { DocumentId = current.Id, ActivationId = current.Activation, DocumentCount = 2 };
            Check(current.Id == first.DocumentId && first.ActivationId < state.ActivationId);
            Expect("STALE_ACTIVATION", () => Binding.Check(Host, write, state));
            Expect("STALE_PLAN", () => plans.Consume(write with
            {
                Target = first with { ActivationId = state.ActivationId },
                ValidationId = id
            }, current.Revision));
        });
        Test("mdi/renamed, closed, empty and reopened invalidate identities", () =>
        {
            var doc = new object();
            int reset = 0;
            var map = new DocumentRegistry<object>(() => reset++);
            var open = map.Observe(doc, @"C:\A\same.dwg");
            var oldActivation = open.Activation;
            map.Observe(doc, @"C:\B\same.dwg");
            Check(reset == 1 && oldActivation != open.Activation);
            map.Reconcile([], null);
            Check(!map.IsActive(doc) && reset == 2 && open.Activation == 0);
            var after = map.Observe(doc, @"C:\B\same.dwg");
            Check(after.Id != open.Id && after.Activation > oldActivation);
        });
        Test("mdi/queue cancelled by switch, late callback cannot target B", () =>
        {
            var slot = new CommandSlot();
            var map = new DocumentRegistry<object>(slot.Invalidate);
            var a = new object();
            map.Activate(a);
            var job = new Job(Host, Write);
            string old = "";
            slot.Schedule(job, "FIXED", command => old = command.Split(' ')[1]);
            map.Activate(new object());
            Check(job.Completion.Result is { Code: "WRONG_DOCUMENT", Committed: false });
            Expect("DISPATCH_PENDING", () => slot.Schedule(new Job(Host, Write), "FIXED", _ => { }));
            slot.Closed(Write.Target!.DocumentId);
            var next = new Job(Host, Write with { RequestId = "new" });
            string current = "";
            slot.Schedule(next, "FIXED", command => current = command.Split(' ')[1]);
            Check(slot.Take("FIXED", old) == null && slot.Take("FIXED", null) == null);
            Check(slot.Take("FIXED", current) == next && slot.Take("FIXED", current) == null);
        });
        Test("mdi/committed reply remains owned by A after B becomes current", () =>
        {
            var b = new Broker(Host);
            var d = new MemoryDrawing();
            var receipt = Run(d, broker: b);
            Check(receipt.Committed == true && receipt.Receipt != null);
            var other = Write with { RequestId = "other", Target = Target with { DocumentId = "B", ActivationId = 3 } };
            Check(b.Submit(other).Result.Code == "RECEIPT_PENDING");
            var wrong = new Request(2, "ack", "acknowledge", SessionId: Host.SessionId,
                ReferenceId: other.RequestId, Receipt: receipt.Receipt);
            Check(b.Submit(wrong).Result.Code == "BAD_RECEIPT");
            Check(b.Submit(Write).Result is { DocumentId: "doc1", ActivationId: 1, Committed: true });
            Check(b.PendingWriteId == Write.RequestId && d.Commits == 1);
            Check(b.Submit(wrong with { ReferenceId = Write.RequestId }).Result.Ok && b.PendingWriteId == null);
        });
        Test("mdi/host rejects unlisted path even with current matching target", () =>
        {
            const string path = @"C:\not-allowed\rack-demo.dwg";
            Expect("INSPECTION_ONLY", () => Binding.Check(Host,
                Write with { Target = Target with { ExpectedPath = path } }, State with { FullName = path }));
        });
    }

    private static void MethodTests()
    {
        static Request Parse(object value) => Wire.Parse(JsonSerializer.SerializeToUtf8Bytes(value, Wire.Json));
        var target = Target;
        var args = new { document_id = target.DocumentId, space = "Model", if_revision = 0 };
        var coordinates = Write.Coordinates;
        Test("methods/high-impact methods require independent grants", () =>
        {
            var broker = new Broker(Host, extended: true);
            foreach (string method in new[] { "isolate_block", "update_shared_definition", "erase_markers" })
            {
                var request = Parse(new
                {
                    version = 2,
                    action = "validate",
                    requestId = method,
                    target,
                    coordinates,
                    method,
                    args
                });
                Check(broker.Submit(request).Result.Code == "SCOPE_DENIED" && broker.Pending == null);
            }
            var export = Parse(new
            {
                version = 2,
                action = "export_copy",
                requestId = "out",
                target,
                method = "frame_copy",
                args
            });
            Check(broker.Submit(export).Result.Code == "SCOPE_DENIED" && broker.Pending == null);
            Check(broker.Submit(export).Result is { Code: "SCOPE_DENIED", Replayed: true });
            var data = JsonSerializer.SerializeToElement(broker.Submit(new(2, "caps", "capabilities")).Result.Data, Wire.Json);
            var names = data.GetProperty("methods").EnumerateArray().Select(x => x.GetString()).ToHashSet();
            Check(!names.Contains("erase_markers") && !names.Contains("update_shared_definition") &&
                !data.GetProperty("actions").EnumerateArray().Any(x => x.GetString() == "export_copy"));
        });
        Test("methods/reject conflicting identity, revision and operation forms", () =>
        {
            Expect("BAD_TARGET", () => Parse(new
            {
                version = 2,
                action = "read",
                requestId = "m1",
                target,
                method = "query_entities",
                args = new { document_id = "wrong", space = "Model", if_revision = 0 }
            }));
            Expect("BAD_TARGET", () => Parse(new
            {
                version = 2,
                action = "read",
                requestId = "m2",
                target,
                method = "get_layers",
                args = new { document_id = target.DocumentId, space = "Model", if_revision = -1 }
            }));
            Expect("BAD_METHOD", () => Parse(new
            {
                version = 2,
                action = "validate",
                requestId = "m3",
                target,
                coordinates,
                method = "create_group",
                args,
                operations = new[] { new { op = "line", id = "a" } }
            }));
            Expect("BAD_METHOD", () => Parse(new
            { version = 2, action = "read", requestId = "m4", target, method = "update_group", args }));
            Expect("BAD_CURSOR", () => Parse(new { version = 2, action = "changes", requestId = "m5", target }));
        });
        Test("methods/read-only v2 cannot queue an extended write", () =>
        {
            var b = new Broker(Host, inspectionOnly: true, extended: true);
            var w = Parse(new
            {
                version = 2,
                action = "validate",
                requestId = "w",
                target,
                coordinates,
                method = "create_entities_batch",
                args
            });
            Check(b.Submit(w).Result.Code == "INSPECTION_ONLY" && b.Pending == null);
            var r = Parse(new { version = 2, action = "read", requestId = "r", target, method = "get_layers", args });
            var pending = b.Submit(r);
            b.Pending!.Run(j => { Binding.Check(Host with { TestPaths = [] }, j.Request, State); return "read"; }, _ => { });
            Check(pending.Result.Ok);
            Check(new Broker(Host, extended: true).Submit(w with { Method = "isolate_block" }).Result.Code == "SCOPE_DENIED");
        });
        Test("methods/preview digest changes invalidate a plan", () =>
        {
            var w = Parse(new
            {
                version = 2,
                action = "validate",
                requestId = "c",
                target,
                coordinates,
                method = "create_entities_batch",
                args
            });
            var p = new Plans(TimeProvider.System);
            var id = p.Issue(w, 0, "approved");
            var apply = w with { RequestId = "d", Action = "apply", ValidationId = id };
            Expect("STALE_PLAN", () => p.Consume(apply with { Method = "update_entities_batch" }, 0));
            Expect("STALE_PLAN", () => p.Consume(apply with { Args = JsonSerializer.SerializeToElement(new { args, other = true }) }, 0));
            Check(p.Consume(apply, 0) == "approved");
        });
    }

    private static void HostTests()
    {
        Test("inspection/process lifetime and exact document", () =>
        {
            var scope = JsonSerializer.Deserialize<InspectionScope>(
                """{"processId":123,"startTimeUtcTicks":638000000000000123,"drawingName":"模板 - 副本.dwg"}""", Wire.Json)!;
            const string file = @"D:\测试\模板 - 副本.dwg";
            const long ticks = 638000000000000123;
            Check(scope.Bind(123, ticks, 1, file, file) == file);
            Expect("STALE_SESSION", () => scope.Bind(124, ticks, 1, file, file));
            Expect("STALE_SESSION", () => scope.Bind(123, ticks + 1, 1, file, file));
            Expect("WRONG_DOCUMENT", () => scope.Bind(123, ticks, 0, file, file));
            Expect("WRONG_DOCUMENT", () => scope.Bind(123, ticks, 1, file, @"C:\测试\模板 - 副本.dwg"));
            Expect("WRONG_DOCUMENT", () => scope.Bind(123, ticks, 1, Host.TestPaths[0], Host.TestPaths[0]));
        });
        Test("inspection/no writes, prompts, previews or generic queries enter host queue", () =>
        {
            var b = new Broker(Host, inspectionOnly: true);
            foreach (var action in Wire.Actions.Except(["capabilities", "discover", "documents", "status"]))
            {
                var rejected = b.Submit(Write with { Action = action });
                Check(rejected.IsCompletedSuccessfully
                    && rejected.Result is { Code: "INSPECTION_ONLY", Committed: false });
                Check(b.Pending == null && b.PendingWriteId == null);
            }
            var caps = b.Submit(new Request(2, "c", "capabilities")).Result;
            var fields = JsonSerializer.SerializeToElement(caps.Data, Wire.Json);
            Check(fields.GetProperty("inspectionOnly").GetBoolean()
                && !fields.GetProperty("sandboxOnly").GetBoolean()
                && fields.GetProperty("operations").GetArrayLength() == 0
                && fields.GetProperty("actions").GetArrayLength() == 4);
            var status = b.Submit(new Request(2, "s", "status"));
            b.Pending!.Run(_ => "read", _ => { });
            Check(status.Result is { Ok: true, Committed: false });
        });
        Test("binding/DWGTITLED and both full paths", () =>
        {
            string path = Host.TestPaths[0];
            Check(Binding.MatchesNamedDrawing((short)1, path, path, path));
            Check(Binding.MatchesNamedDrawing(true, path, path, path));
            Check(!Binding.MatchesNamedDrawing(0, path, path, path));
            Check(!Binding.MatchesNamedDrawing(null, path, path, path));
            Check(!Binding.MatchesNamedDrawing(1, path, @"D:\测试\rack-demo.dwg", path));
            Check(!Binding.MatchesNamedDrawing(1, "rack-demo.dwg", path, path));
        });
        Test("binding/sole target", () => Binding.Check(Host, Write, State));
        Test("binding/paper space table permission does not admit geometry or saves", () =>
        {
            var controlled = Host with { Controlled = true, TestPaths = [] };
            var paper = Write with { Target = Target with { Space = "layout" } };
            var layout = State with { IsModelSpace = false };
            Binding.Check(controlled, paper with { Method = "update_table" }, layout);
            Expect("WRONG_SPACE", () => Binding.Check(controlled, paper, layout));
            Expect("WRONG_SPACE", () => Binding.Check(controlled, paper with { Method = "save" }, layout));
            Expect("READ_ONLY", () => Binding.Check(controlled, paper with { Method = "copy_table" },
                layout with { IsReadOnly = true }));
        });
        Test("document/choose explicitly, block unacknowledged writes and prevent late cancel", () =>
        {
            var req = Write with { Action = "document", RequestId = "visit", Method = "activate_document" };
            Check(new Broker(Host, extended: true).Submit(req).Result.Code == "SCOPE_DENIED");
            var b = new Broker(Host with { Controlled = true, TestPaths = [] }, extended: true);
            var pending = b.Submit(req);
            b.Pending!.Run(job =>
            {
                job.BeginDocument();
                Check(!job.Cancel());
                return new { selected = true };
            }, _ => { });
            Check(pending.Result is { Ok: true, Committed: false } && b.Submit(req).Result.Replayed);
            var work = b.Submit(Write);
            b.Pending!.Run(job => { job.BeginCommit(); job.MarkCommitted(); return new { }; }, _ => { });
            Check(work.Result.Ok && b.Submit(req with { RequestId = "late" }).Result.Code == "RECEIPT_PENDING");
        });
        Test("controlled/ordinary DWG binding rejects wrong targets and invalid states", () =>
        {
            var identity = Host with { TestPaths = [], Controlled = true };
            Binding.Check(identity, Write, State with { DocumentCount = 4 });
            Check(!identity.AllowsDrawing(@"C:\项目\模板.dwt") && !identity.AllowsDrawing("untitled.dwg"));
            Expect("WRONG_DOCUMENT", () => Binding.Check(identity, Write, State with { IsNamed = false }));
            Expect("WRONG_DOCUMENT", () => Binding.Check(identity, Write, State with { DocumentId = "other" }));
            Expect("WRONG_DOCUMENT", () => Binding.Check(identity, Write, State with { FullName = @"C:\其他\rack-demo.dwg" }));
            Expect("STALE_ACTIVATION", () => Binding.Check(identity, Write, State with { ActivationId = 3 }));
            Expect("READ_ONLY", () => Binding.Check(identity, Write, State with { IsReadOnly = true }));
            Expect("CAD_BUSY", () => Binding.Check(identity, Write, State with { CmdActive = 1 }));
            Expect("WRONG_SPACE", () => Binding.Check(identity, Write, State with { IsModelSpace = false }));
            Expect("UNIT_MISMATCH", () => Binding.Check(identity, Write, State with { Unit = "unknown" }));
        });
        Test("controlled/capabilities and direct requests fail closed for excluded operations", () =>
        {
            var b = new Broker(Host with { TestPaths = [], Controlled = true }, extended: true);
            var caps = JsonSerializer.SerializeToElement(b.Submit(new(2, "caps", "capabilities")).Result.Data, Wire.Json);
            Check(caps.GetProperty("controlledWrite").GetBoolean() && !caps.GetProperty("sandboxOnly").GetBoolean()
                && !caps.GetProperty("autoSave").GetBoolean() && !caps.GetProperty("inspectionOnly").GetBoolean());
            var methods = caps.GetProperty("methods").EnumerateArray().Select(v => v.GetString()).ToHashSet();
            Check(methods.Contains("create_entities_batch") && methods.Contains("update_entities_batch")
                && methods.Contains("isolate_block") && !methods.Contains("erase_markers")
                && !methods.Contains("update_shared_definition"));
            Check(!caps.GetProperty("actions").EnumerateArray().Any(v => v.GetString() == "export_copy"));
            foreach (var method in new[] { "erase_markers", "delete_all" })
                foreach (var action in new[] { "validate", "apply" })
                    Check(b.Submit(Write with { Action = action, RequestId = action + method, Method = method }).Result.Code
                        == "SCOPE_DENIED");
            Check(b.Submit(Write with { Action = "export_copy", Method = "frame_copy" }).Result.Code == "SCOPE_DENIED");
            foreach (var method in Wire.ApprovalMethods)
                Check(b.Submit(Write with { RequestId = "without-" + method, Method = method }).Result.Code
                    == "APPROVAL_REQUIRED");
            Check(caps.GetProperty("approvalMethods").GetArrayLength() == Wire.ApprovalMethods.Length);
            Check(b.Pending == null && b.PendingWriteId == null);
        });
        Test("controlled/consent binds one exact preview, operation and document", () =>
        {
            var plans = new Plans(TimeProvider.System);
            var validation = Write with
            {
                RequestId = "check",
                Action = "validate",
                Method = "erase_entities",
                Operations = null,
                Args = JsonSerializer.SerializeToElement(new
                {
                    document_id = Target.DocumentId,
                    if_revision = 3,
                    space = "Model",
                    expected_insunits = 4
                })
            };
            string digest = Wire.Digest(new { count = 1, handle = "A0" });
            string id = plans.Issue(validation, 3, digest);
            var grant = new Approval("approve_once", Target.ExpectedPath, "erase_entities", id, digest);
            var apply = validation with { RequestId = "release", Action = "apply", Approval = grant, ValidationId = id };
            foreach (var bad in new[] { grant with { ExpectedPath = @"C:\other.dwg" },
                grant with { Decision = "always" }, grant with { Method = "save" }, grant with { ValidationId = "different" },
                grant with { PreviewDigest = Wire.Digest("another preview") } })
                Expect("APPROVAL_MISMATCH", () => plans.Check(apply with { Approval = bad }, 3));
            Expect("STALE_PLAN", () => plans.Check(apply, 4));
            Check(plans.Consume(apply, 3) == digest);
            Expect("STALE_PLAN", () => plans.Consume(apply, 3));
        });
        Test("binding/active and native drawing units must agree", () =>
        {
            Check(Binding.DrawingUnit(4, 4) == "mm" && Binding.DrawingUnit(6, 6) == "m");
            Check(Binding.DrawingUnit(4, 6) == "unknown" && Binding.DrawingUnit(6, 4) == "unknown");
            Check(Binding.DrawingUnit(0, 0) == "unknown" && Binding.DrawingUnit(1, 1) == "unknown");
        });
        Test("binding/multiple documents with explicit active target", () =>
            Binding.Check(Host, Write, State with { DocumentCount = 3 }));
        foreach (var (name, state, code) in new[]
        {
            ("wrong path", State with { FullName = @"D:\测试\rack-demo.dwg" }, "WRONG_DOCUMENT"),
            ("wrong session", State with { SessionId = "other" }, "WRONG_DOCUMENT"),
            ("reopened", State with { DocumentId = "doc2" }, "WRONG_DOCUMENT"),
            ("inactive", State with { IsActive = false }, "WRONG_DOCUMENT"),
            ("unnamed", State with { IsNamed = false }, "WRONG_DOCUMENT"),
            ("no documents", State with { DocumentCount = 0 }, "WRONG_DOCUMENT"),
            ("returned to original", State with { ActivationId = 3 }, "STALE_ACTIVATION"),
            ("layout", State with { IsModelSpace = false }, "WRONG_SPACE"),
            ("read-only", State with { IsReadOnly = true }, "READ_ONLY"),
            ("command active", State with { CmdActive = 1 }, "CAD_BUSY"),
            ("command name", State with { Command = "MOVE" }, "CAD_BUSY"),
            ("units", State with { Unit = "m" }, "UNIT_MISMATCH"),
            ("undo disabled", State with { UndoCtl = 0 }, "UNDO_UNAVAILABLE"),
            ("undo group", State with { UndoCtl = 9 }, "UNDO_UNAVAILABLE")
        }) Test($"binding/{name}", () => Expect(code, () => Binding.Check(Host, Write, state)));
        Test("binding/modal self only", () => Binding.Check(Host, Write,
            State with { CmdActive = 1, Command = "TEST" }, "TEST"));
        Test("binding/nested command", () => Expect("CAD_BUSY", () => Binding.Check(Host, Write,
            State with { CmdActive = 3, Command = "TEST" }, "TEST")));
        Test("plan/single use", () =>
        {
            var plans = new Plans(TimeProvider.System);
            string ticket = plans.Issue(Write with { RequestId = "v", Action = "validate" }, 0);
            plans.Consume(Write with { ValidationId = ticket }, 0);
            Expect("STALE_PLAN", () => plans.Consume(Write with { ValidationId = ticket }, 0));
        });
        Test("plan/changed document", () =>
        {
            var plans = new Plans(TimeProvider.System);
            string ticket = plans.Issue(Write with { RequestId = "v" }, 0);
            Expect("STALE_PLAN", () => plans.Consume(Write with { ValidationId = ticket }, 1));
        });
        Test("plan/changed geometry", () =>
        {
            var plans = new Plans(TimeProvider.System);
            string ticket = plans.Issue(Write with { RequestId = "v" }, 0);
            Expect("STALE_PLAN", () => plans.Consume(Write with { ValidationId = ticket, Operations = [Rack[0]] }, 0));
        });
        Test("dispatch/change after idle", () =>
        {
            var plans = new Plans(TimeProvider.System);
            var slot = new CommandSlot();
            var drawing = new MemoryDrawing();
            var id = plans.Issue(Write with { RequestId = "check" }, drawing.Revision);
            var job = new Job(Host, Write with { ValidationId = id });
            plans.Check(job.Request, drawing.Revision);
            string ticket = "";
            slot.Schedule(job, "WRITE", command => ticket = command.Split(' ')[1]);
            drawing.Revision++;
            slot.Take("WRITE", ticket)!.Run(j =>
            {
                plans.Consume(j.Request, drawing.Revision);
                return Batch.Apply(drawing, j);
            }, _ => { });
            Check(job.Completion.Result.Code == "STALE_PLAN" && drawing.Commits == 0);
        });
        Test("dispatch/cancel then late callback", () =>
        {
            var slot = new CommandSlot();
            var job = new Job(Host, Write);
            var next = new Job(Host, Write with { RequestId = "other" });
            string ticket = "";
            slot.Schedule(job, "WRITE", command => ticket = command.Split(' ')[1]);
            slot.Invalidate();
            Check(slot.IsStalled && slot.Take("PROMPT", ticket) == null);
            Expect("DISPATCH_PENDING", () => slot.Schedule(next, "WRITE", _ => { }));
            Check(slot.Take("WRITE", ticket) == null && !slot.IsStalled);
            slot.Schedule(next, "WRITE", command => ticket = command.Split(' ')[1]);
            Check(slot.Take("WRITE", ticket) == next);
        });
        Test("dispatch/send throws", () =>
        {
            var slot = new CommandSlot();
            var job = new Job(Host, Write);
            string ticket = "";
            try { slot.Schedule(job, "WRITE", command => { ticket = command.Split(' ')[1]; throw new IOException(); }); }
            catch (IOException) { }
            Check(slot.IsStalled && job.Completion.Result.Code == "DISPATCH_UNKNOWN" && slot.Take("WRITE", ticket) == null);
        });
    }

    private static void BatchTests()
    {
        Test("batch/create update preserve other rows", () =>
        {
            var drawing = new MemoryDrawing();
            var result = Run(drawing);
            Check(result is { Ok: true, Committed: true, Saved: false } && drawing.Rows.Count == 4);
            Check(drawing.Rows["13"].Measurement == 5000);
            var update = Write with
            {
                Operations = [
                new("p2", "setLine", "0", [5000,0,0], [5000,3600,0], "11", [5000,0,0], [5000,3000,0]),
                new("b1", "setLine", "0", [0,2000,0], [5000,3600,0], "12", [0,2000,0], [5000,3000,0])
            ]
            };
            Check(Run(drawing, update).Ok && drawing.Rows.Count == 4);
            Check(drawing.Rows["11"].End![1] == 3600 && drawing.Rows["12"].End![1] == 3600);
            Check(Run(drawing, update).Code == "STALE_OBJECT" && drawing.Commits == 2);
        });
        Test("batch/locked layer", () =>
        {
            var d = new MemoryDrawing();
            d.Layer = d.Layer with { Locked = true };
            Check(Run(d).Code == "BAD_LAYER" && d.Commits == 0);
        });
        Test("batch/invalid style before writing", () =>
        {
            var d = new MemoryDrawing();
            d.Style = d.Style with { LinearFactor = 2 };
            Check(Run(d).Code == "BAD_STYLE" && d.Rows.Count == 0);
        });
        Test("batch/abort after two writes", () =>
        {
            var d = new MemoryDrawing { FailAfter = 2 };
            Check(Run(d) is { Committed: false, Ok: false } && d.Rows.Count == 0 && d.Commits == 0 && d.Aborts == 1);
        });
        Test("batch/target changed before commit", () =>
        {
            var job = new Job(Host, Write);
            var d = new MemoryDrawing();
            job.Run(j => Batch.Apply(d, j, () => Binding.Check(Host, Write, State with { IsActive = false })), _ => { });
            Check(job.Completion.Result.Code == "WRONG_DOCUMENT" && d.Aborts == 1 && d.Rows.Count == 0);
        });
        foreach (bool abort in new[] { true, false })
            Test(abort ? "batch/abort failure" : "batch/dispose failure", () =>
            {
                var b = new Broker(Host);
                var d = new MemoryDrawing { FailAfter = 1, FailAbort = abort, FailCleanup = !abort };
                Check(Run(d, broker: b) is { Code: "ROLLBACK_UNKNOWN", Committed: null });
                Check(b.Blocked && Run(d, Write with { RequestId = "new" }, b).Code == "WRITE_BLOCKED");
            });
        Test("preview/require known modification state and a writable document", () =>
        {
            Expect("READ_ONLY", () => Binding.RequirePlotCopy(true, 1));
            Expect("PREVIEW_ENVIRONMENT", () => Binding.RequirePlotCopy(false, -1));
            Binding.RequirePlotCopy(false, 0);
            Binding.RequirePlotCopy(false, 16);
            Binding.RequirePlotCopy(false, 17);
        });
        Test("preview/unconfirmed environment blocks further plot and writes, permits status", () =>
        {
            var b = new Broker(Host);
            var p = new Request(2, "plot1", "preview", Target, Write.Coordinates, Window: [0, 0, 1, 1]);
            var reply = b.Submit(p);
            b.Pending!.Run(j => { j.BeginExport(); throw new PreviewStateException(new InvalidDataException()); }, _ => { });
            Check(reply.Result is { Ok: false, Committed: null, Code: "PREVIEW_STATE_UNKNOWN" });
            Check(b.Blocked && b.Submit(Write).Result.Code == "WRITE_BLOCKED");
            Check(b.Submit(p with { RequestId = "plot2" }).Result.Code == "WRITE_BLOCKED");
            Check(b.Submit(new(2, "caps", "capabilities")).Result.Ok);
        });
        Test("batch/export cancellation boundary", () =>
        {
            var job = new Job(Host, new(2, "p", "preview"));
            job.Run(j => { j.BeginExport(); Check(!j.Cancel()); return "done"; }, _ => { });
            Check(job.Completion.Result.Ok && job.Completion.Result.Committed == false);
        });
        Test("batch/stage mismatch", () =>
        {
            var d = new MemoryDrawing { CorruptStage = true };
            Check(Run(d).Code == "GEOMETRY_MISMATCH" && d.Commits == 0);
        });
        Test("batch/cancel while editing", () =>
        {
            var job = new Job(Host, Write);
            var d = new MemoryDrawing { AfterPerform = () => job.Cancel() };
            job.Run(j => Batch.Apply(d, j), _ => { });
            Check(job.Completion.Result.Code == "CANCELLED" && d.Commits == 0);
        });
        Test("batch/cancel too late", () =>
        {
            var job = new Job(Host, Write);
            var d = new MemoryDrawing { AtCommit = () => Check(!job.Cancel()) };
            job.Run(j => Batch.Apply(d, j), _ => { });
            Check(job.Completion.Result.Ok && d.Commits == 1);
        });
        Test("batch/commit outcome unknown", () =>
        {
            var b = new Broker(Host);
            var d = new MemoryDrawing { FailCommit = true };
            Check(Run(d, broker: b) is { Code: "COMMIT_UNKNOWN", Committed: null });
            Check(Run(d, Write with { RequestId = "w2" }, b).Code == "WRITE_BLOCKED" && d.Commits == 1);
        });
        Test("batch/post-commit failure", () =>
        {
            var b = new Broker(Host);
            var d = new MemoryDrawing { CorruptPost = true };
            Check(Run(d, broker: b) is { Code: "VERIFY_FAILED", Committed: true });
            Check(Run(d, Write with { RequestId = "w2" }, b).Code == "WRITE_BLOCKED" && d.Rows.Count == 4);
        });
    }

    private static void UndoTests()
    {
        static (UndoGuard Gate, MemoryDrawing Drawing, Snapshot Before) Setup()
        {
            var d = new MemoryDrawing();
            var before = d.Read();
            var gate = new UndoGuard();
            var write = new Job(Host, Write);
            write.Run(j => Batch.Apply(d, j, record: (a, b) => gate.Record(j, a, b)), _ => { });
            gate.OnIdle(d.Revision);
            return (gate, d, before);
        }
        var request = new Request(2, "u", "undo", Target, ReferenceId: Write.RequestId);
        Test("undo/unknown or switched units cannot restore a prior undo lease", () =>
        {
            Expect("UNIT_MISMATCH", () => Binding.Check(Host, request, State with { Unit = "unknown" }));
            var (gate, drawing, _) = Setup();
            gate.ObserveUnit("mm");
            gate.Check(request, drawing.Revision);
            gate.ObserveUnit("m");
            gate.ObserveUnit("mm");
            Expect("STALE_UNDO", () => gate.Check(request, drawing.Revision));
        });
        Test("undo/one-shot and repeat rejection", () =>
        {
            var (gate, d, before) = Setup();
            int calls = 0;
            var first = new Job(Host, request);
            first.Run(j => gate.Execute(j, () => d.Revision, () => calls == 0 ? d.Read() : before,
                () => { }, () => calls++), _ => { });
            Check(calls == 1 && first.Completion.Result is { Committed: true, Ok: true });
            Expect("STALE_UNDO", () => gate.Check(request, d.Revision));
        });
        Test("undo/unsolicited change between readback and idle invalidates U", () =>
        {
            var gate = new UndoGuard();
            var job = new Job(Host, Write);
            job.Run(j =>
            {
                j.BeginCommit();
                j.MarkCommitted();
                gate.RecordExternal(j, 7);
                return "verified";
            }, _ => { });
            gate.OnIdle(8);
            Check(gate.Candidate(8) == null && gate.Candidate(7) == null);
            Expect("STALE_UNDO", () => gate.Check(request, 8));
        });
        Test("undo/wrong request, document or later action", () =>
        {
            var (gate, d, _) = Setup();
            Expect("STALE_UNDO", () => gate.Check(request with { ReferenceId = "other" }, d.Revision));
            Expect("STALE_UNDO", () => gate.Check(request with { Target = Target with { DocumentId = "other" } }, d.Revision));
            Expect("STALE_UNDO", () => gate.Check(request, d.Revision + 1));
            gate.Clear();
            Expect("STALE_UNDO", () => gate.Check(request, d.Revision));
        });
        Test("undo/edited snapshot rejects before native command", () =>
        {
            var (gate, d, _) = Setup();
            d.Rows["10"] = d.Rows["10"] with { End = [100, 200, 0] };
            var undo = new Job(Host, request);
            int calls = 0;
            undo.Run(j => gate.Execute(j, () => d.Revision, d.Read, () => { }, () => calls++), _ => { });
            Check(calls == 0 && undo.Completion.Result is { Code: "STALE_UNDO", Committed: false });
        });
        Test("undo/no effect cannot be reported as success", () =>
        {
            var (gate, d, _) = Setup();
            var broker = new Broker(Host);
            var job = broker.Submit(request);
            broker.Pending!.Run(j => gate.Execute(j, () => d.Revision, d.Read, () => { }, () => { }), _ => { });
            Check(job.Result is { Code: "UNDO_UNKNOWN", Committed: null } && broker.Blocked);
        });
        Test("undo/noop not eligible", () =>
        {
            var (gate, d, _) = Setup();
            gate.Record(new Job(Host, Write), d.Read(), d.Read());
            gate.OnIdle(d.Revision);
            Check(gate.Candidate(d.Revision) == null);
        });
    }

    private static void BrokerTests()
    {
        Test("broker/rejected while busy never executes on later replay", () =>
        {
            var b = new Broker(Host);
            var read = b.Submit(new(2, "read1", "status"));
            Check(b.Submit(Write).Result.Code == "BUSY");
            b.Pending!.Run(_ => "done", _ => { });
            Check(read.Result.Ok);
            Check(b.Submit(Write).Result is { Code: "BUSY", Replayed: true, Committed: false });
            Check(b.Submit(Write with { Operations = [Rack[0]] }).Result.Code == "ID_CONFLICT");
            Check(b.Pending == null && b.PendingWriteId == null);
        });
        Test("broker/reconciliation cannot override reported mismatch", () =>
        {
            var b = new Broker(Host);
            var original = Run(new MemoryDrawing(), broker: b);
            var failure = new Request(2, "fail", "verification_failed", SessionId: Host.SessionId,
                ReferenceId: Write.RequestId, Receipt: original.Receipt);
            Check(b.Submit(failure with { Receipt = "bogus" }).Result.Code == "BAD_RECEIPT" && !b.Blocked);
            Check(b.Submit(failure).Result.Ok && b.Blocked);
            Check(b.Submit(failure with { Action = "acknowledge" }).Result.Code == "WRITE_BLOCKED");
            Check(b.Submit(Write with { RequestId = "w-again" }).Result.Code == "WRITE_BLOCKED");
            Check(b.PendingWriteId == Write.RequestId && b.Submit(Write).Result.Replayed);
        });
        Test("broker/receipt refusal retained after original acknowledgement", () =>
        {
            var b = new Broker(Host);
            var first = Run(new MemoryDrawing(), broker: b);
            var later = Write with { RequestId = "late" };
            Check(b.Submit(later).Result.Code == "RECEIPT_PENDING");
            Check(b.Submit(new(2, "ack", "acknowledge", SessionId: Host.SessionId,
                ReferenceId: Write.RequestId, Receipt: first.Receipt)).Result.Ok);
            Check(b.Submit(later).Result is { Code: "RECEIPT_PENDING", Replayed: true });
            Check(b.Pending == null);
        });
        Test("broker/duplicate and conflicting ids", () =>
        {
            var b = new Broker(Host);
            var d = new MemoryDrawing();
            var results = new Task<Response>[64];
            Parallel.For(0, results.Length, i => { results[i] = b.Submit(Write); });
            b.Pending!.Run(job => Batch.Apply(d, job), _ => { });
            Check(results.Count(task => task.Result.Ok) == 1
                && results.Count(task => task.Result.Code == "IN_PROGRESS") == 63 && Run(d, broker: b).Ok);
            Check(d.Commits == 1 && b.Submit(Write with { Operations = [Rack[0]] }).Result.Code == "ID_CONFLICT");
        });
        Test("broker/exclusive and cancel queued", () =>
        {
            var b = new Broker(Host);
            var original = b.Submit(Write);
            Check(b.Submit(Write with { RequestId = "w2" }).Result.Code == "BUSY");
            Check(b.Submit(new(2, "cc", "cancel", SessionId: Host.SessionId, ReferenceId: "w1")).Result.Ok);
            Check(original.Result.Code == "CANCELLED" && b.Pending == null);
        });
        Test("broker/idle expiry", () =>
        {
            var b = new Broker(Host, TimeSpan.FromMilliseconds(20));
            var original = b.Submit(Write);
            var pending = b.Pending!;
            Check(original.Wait(TimeSpan.FromSeconds(2)) && original.Result.Code == "QUEUE_TIMEOUT");
            Check(!pending.TryStart());
        });
        Test("broker/shutdown", () =>
        {
            var b = new Broker(Host);
            var original = b.Submit(Write);
            b.Stop();
            Check(original.Result.Code == "STOPPED" && b.Submit(Write).Result.Code == "STOPPED");
        });
    }
}

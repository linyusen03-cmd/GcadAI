using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using Obj = System.Collections.Generic.Dictionary<string, object>;
using static GcadAI.PortableClient.PipeClient;

namespace GcadAI.PortableClient;

internal static class Program
{
    private static readonly string[] Methods =
    {
        "create_entities_batch", "update_entities_batch", "create_layers_batch",
        "update_layers_batch", "create_group", "update_group", "isolate_block",
        "create_table", "update_table", "copy_table",
        "create_block", "copy_block", "switch_blocks",
        "update_viewport"
    };
    private static readonly string[] Gated = { "erase_entities", "update_shared_definition", "save", "save_as", "trim_table",
        "reassociate_dimension", "rename_block", "export_selection",
        "export_dxf", "export_wmf",
        "plot_pdf"};

    private static readonly Dictionary<string, string> Options = new(StringComparer.Ordinal);
    private static readonly string Plans = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "plans");

    private sealed class Refusal(string code, string reason) : Exception(reason)
    {
        internal string Code => code;
    }

    private static void Check(bool valid, string reason, string code = "CLIENT_ERROR")
    {
        if (!valid) throw new Refusal(code, reason);
    }

    private static string Option(string name) => Options.TryGetValue(name, out var value) ? value : null;
    private static string Required(string name) => Option(name) ?? throw new Refusal("MISSING_OPTION", "Missing --" + name);
    private static bool Id(string value) => value != null && Regex.IsMatch(value, @"\A[a-f0-9]{32}\z");
    private static bool SamePath(object a, object b) => a is string x && b is string y &&
        Regex.IsMatch(x, @"\A(?:[a-zA-Z]:\\|\\\\[^\\]+\\[^\\]+\\)") &&
        string.Equals(x, y, StringComparison.OrdinalIgnoreCase);

    private static Obj Input()
    {
        string file = Option("input");
        if (file == null) return new Obj();
        if (file == "-")
        {
            using var reader = Console.OpenStandardInput();
            using var data = new MemoryStream();
            var part = new byte[8192];
            for (int count; (count = reader.Read(part, 0, part.Length)) > 0;)
            {
                Check(data.Length + count <= MaxBytes, "Input is too large.");
                data.Write(part, 0, count);
            }
            return Parse(Utf8.GetString(data.ToArray()).TrimStart('\uFEFF'));
        }
        Check(new FileInfo(file).Length <= MaxBytes, "Input is too large.");
        return Parse(File.ReadAllText(file, Utf8));
    }

    private static Obj Current(PipeClient client, string expected)
    {
        var reply = client.Call(Request("status"));
        if (!Equals(reply["ok"], true)) return reply;
        var data = (Obj)reply["data"];
        var a = data["active"] as Obj;
        Check(a != null && Equals(a["named"], true) && Equals(a["isActive"], true),
              "No verified active named DWG.", "UNVERIFIED_DOCUMENT");
        var target = (Obj)a["target"];
        string path = (string)target["expectedPath"];
        var docs = ((object[])data["documents"]).Cast<Obj>().Where(x => Equals(x["active"], true)).ToArray();
        Check(docs.Length == 1 && Equals(docs[0]["named"], true) && Equals(docs[0]["documentId"], target["documentId"]) &&
              Equals(docs[0]["readOnly"], a["isReadOnly"]) && SamePath(path, docs[0]["path"]) &&
              SamePath(path, data["activeDatabasePath"]) && (expected == null || SamePath(path, expected)) &&
              Equals(target["sessionId"], client.SessionId) && Id((string)target["documentId"]) &&
              Convert.ToInt64(target["activationId"]) > 0, "Active drawing does not match.", "WRONG_DOCUMENT");
        Check(Equals(a["cmdActive"], 0) && Equals(a["quiescent"], true) && Equals(a["editorQuiescent"], true),
              "CAD is busy.", "CAD_BUSY");
        var summary = data["summary"] as Obj;
        Check(summary != null && !string.IsNullOrWhiteSpace((string)summary["currentLayer"]) &&
              Convert.ToInt32(summary["layerCount"]) > 0 && ((object[])summary["sample"]).Length > 0,
              "Missing layer evidence.", "UNVERIFIED_DOCUMENT");
        reply["verified"] = true;
        return reply;
    }

    private static void SavePlan(string id, Obj request)
    {
        Check(Id(id), "Invalid plan id.");
        var dir = Directory.CreateDirectory(Plans);
        Check(!dir.Attributes.HasFlag(FileAttributes.ReparsePoint), "Redirected plan directory.");
        byte[] bytes = Utf8.GetBytes(Encode(request));
        using var file = new FileStream(Path.Combine(Plans, id + ".json"), FileMode.CreateNew, FileAccess.Write, FileShare.None);
        file.Write(bytes, 0, bytes.Length);
    }

    private static Obj LoadPlan(Obj target, Obj active)
    {
        string id = Required("plan");
        Check(Id(id), "Invalid plan id.");
        var file = new FileInfo(Path.Combine(Plans, id + ".json"));
        Check(file.Exists && !file.Attributes.HasFlag(FileAttributes.ReparsePoint) &&
              !file.Directory.Attributes.HasFlag(FileAttributes.ReparsePoint) && file.Length <= MaxBytes,
              "Original plan missing or unreadable.", "STALE_PLAN");
        Obj plan = Parse(File.ReadAllText(file.FullName, Utf8));
        var args = (Obj)plan["args"];
        var keys = new[] { "version", "requestId", "action", "target", "coordinates", "method", "args", "validationId" };
        Check(plan.Count == keys.Length && keys.All(plan.ContainsKey) && Equals(plan["version"], 2) && Id((string)plan["requestId"]) &&
              Equals(plan["action"], "apply") && Equals(plan["validationId"], id) &&
              (Methods.Contains((string)plan["method"]) || Gated.Contains((string)plan["method"])) &&
              SameTarget(target, (Obj)plan["target"]) &&
              Equals(args["if_revision"], active["revision"]) && Equals(args["expected_insunits"], active["insunits"]) &&
              Equals(args["space"], Equals(target["space"], "model") ? "Model" : active["layout"]) &&
              Equals(((Obj)plan["coordinates"])["unit"], active["unit"]), "Stale or changed plan.", "STALE_PLAN");
        if (Gated.Contains((string)plan["method"]))
        {
            Check(Option("approval") != null, "This specific plan requires --approval FILE.", "APPROVAL_REQUIRED");
            var fileName = Required("approval");
            Check(new FileInfo(fileName).Length <= 8192, "Approval file too large.");
            var consent = Parse(File.ReadAllText(fileName, Utf8));
            Check(consent.Count == 5 && Equals(consent["decision"], "approve_once") &&
                  Equals(consent["method"], plan["method"]) && Equals(consent["validationId"], id) &&
                  Equals(consent["expectedPath"], target["expectedPath"]) &&
                  consent["previewDigest"] is string digest && Regex.IsMatch(digest, @"\A[A-F0-9]{64}\z"),
                  "Approval does not match this plan.", "APPROVAL_MISMATCH");
            plan["approval"] = consent;
        }
        else Check(Option("approval") == null, "Approval is not valid for this method.", "APPROVAL_MISMATCH");
        return plan;
    }

    private static Obj Commit(PipeClient client, Obj request)
    {
        var result = client.Call(request);
        result.TryGetValue("receipt", out var token);
        result.Remove("receipt");
        if (!Equals(result["ok"], true)) return result;
        bool saving = request.TryGetValue("method", out var method) && method is "save" or "save_as" or "export_selection" or "export_dxf" or "export_wmf" or "plot_pdf";
        Check(Equals(result["committed"], true) && Equals(result["saved"], saving) &&
              result["data"] is Obj data && Equals(data["verified"], true), "Unverified result. Check the original ID.",
              "UNVERIFIED_COMMIT");
        if (saving)
        {
            var proof = (Obj)((Obj)result["data"])["receipt"];
            var path = ((Obj)request["target"])["expectedPath"];
            var destination = Equals(method, "save") ? path : ((Obj)request["args"])["destination"];
            Check(Equals(proof["mode"], method) && Equals(proof["disk_verified"], true) &&
                  Equals(proof["source"], path) && Equals(proof["destination"], destination) &&
                  Equals(proof["source_saved"], Equals(method, "save")), "Unexpected save receipt.", "UNVERIFIED_COMMIT");
        }
        if (result.ContainsKey("replayed")) return result;
        Check(token is string t && Id(t), "Missing acknowledgment token.", "RECEIPT_PENDING");
        var ack = Request("acknowledge");
        ack["sessionId"] = client.SessionId;
        ack["referenceId"] = request["requestId"];
        ack["receipt"] = token;
        var received = client.Call(ack);
        Check(Equals(received["ok"], true) && received["data"] is Obj ackData &&
              Equals(ackData["referenceId"], request["requestId"]) && Equals(ackData["received"], true),
              "Check the original ID. Do not repeat.", "RECEIPT_PENDING");
        return result;
    }

    private static Obj Execute(PipeClient client, string action)
    {
        var caps = client.Call(Request("capabilities"));
        if (!Equals(caps["ok"], true) || action == "capabilities") return caps;
        var cap = (Obj)caps["data"];
        Check(Equals(cap["protocol"], 2), "Wrong protocol.");
        if (action is "status" or "documents") return client.Call(Request(action));
        if (action == "request_status")
        {
            var history = Request(action);
            history["sessionId"] = Required("session");
            history["referenceId"] = Required("source");
            var response = client.Call(history);
            if (response["data"] is Obj h && h["result"] is Obj original) original.Remove("receipt");
            return response;
        }
        var current = Current(client, action == "current" ? Option("path") : Required("path"));
        if (action == "current" || !Equals(current["ok"], true)) return current;
        var status = (Obj)current["data"];
        var active = (Obj)status["active"];
        var target = (Obj)active["target"];
        var request = Request(action);
        request["target"] = target;
        if (action == "document")
        {
            var operation = Required("method");
            Check(Equals(cap["controlledWrite"], true) && cap.TryGetValue("documentMethods", out var supported)
                  && ((object[])supported).Contains(operation), "Document operation unavailable.", "SCOPE_DENIED");
            var values = Input();
            foreach (var key in new[] { "document_id", "if_revision", "if_dbmod", "space" })
                Check(!values.ContainsKey(key), "Cannot override the current binding.");
            values["document_id"] = target["documentId"];
            values["if_revision"] = active["revision"];
            values["if_dbmod"] = active["dbmod"];
            values["space"] = Equals(target["space"], "model") ? "Model" : active["layout"];
            request["method"] = operation;
            request["args"] = values;
            var moved = client.Call(request);
            if (!Equals(moved["ok"], true) || moved.ContainsKey("replayed")) return moved;
            var verified = Current(client, (string)values["path"]);
            Check(Equals(verified["ok"], true) &&
                  SameTarget((Obj)((Obj)((Obj)verified["data"])["active"])["target"], (Obj)((Obj)moved["data"])["target"]),
                  "Check the active document before continuing. Do not replay.", "SWITCH_UNVERIFIED");
            moved["verified"] = true;
            return moved;
        }
        if (action != "read")
        {
            bool model = Equals(target["space"], "model");
            bool writable = model ? Equals(active["writeEnabled"], true) :
                active.TryGetValue("tableWriteEnabled", out var table) && Equals(table, true)
                && (action is "apply" or "undo" || (action == "validate" &&
                    Option("method") is "create_table" or "update_table" or "copy_table" or "trim_table" or "update_viewport" or "plot_pdf"));
            Check(Equals(cap["controlledWrite"], true) && Equals(cap["sandboxOnly"], false) &&
                  Equals(cap["inspectionOnly"], false) && Equals(cap["autoSave"], false) &&
                  writable && Equals(active["isReadOnly"], false) && Equals(status["blocked"], false) &&
                  status["pendingWriteId"] == null && (Equals(active["unit"], "mm") && Equals(active["insunits"], 4)
                  || Equals(active["unit"], "m") && Equals(active["insunits"], 6)),
                  "Write guard denied this drawing or session.", "WRITE_UNAVAILABLE");
            if (action == "apply")
            {
                var planned = LoadPlan(target, active);
                if (Equals(planned["method"], "update_viewport"))
                    Check(!model && active.TryGetValue("viewportWriteEnabled", out var allowed) && Equals(allowed, true),
                        "Viewport write unavailable.", "WRITE_UNAVAILABLE");
                return Commit(client, planned);
            }
            if (action == "validate" && Option("method") == "update_viewport")
                Check(!model && active.TryGetValue("viewportWriteEnabled", out var enabled) && Equals(enabled, true),
                    "Viewport write unavailable.", "WRITE_UNAVAILABLE");
            if (action == "undo")
            {
                string source = Required("source");
                Check(Equals(status["undoableRequestId"], source), "Stale undo request.", "STALE_UNDO");
                request["referenceId"] = source;
                return Commit(client, request);
            }
            request["coordinates"] = new Obj { ["frame"] = "WCS", ["unit"] = active["unit"], ["angleUnit"] = "deg" };
            if (action == "preview")
            {
                request["window"] = Input()["window"];
                return client.Call(request);
            }
            Check(action == "validate", "Unsupported operation.");
        }
        string method = Required("method");
        Check(action == "read" || Methods.Contains(method) ||
              Gated.Contains(method) && cap.TryGetValue("approvalMethods", out var gated) &&
              ((object[])gated).Contains(method), "Method not enabled.", "SCOPE_DENIED");
        var parameters = Input();
        foreach (var field in new[] { "document_id", "space", "if_revision", "expected_insunits", "target",
                                     "coordinates", "validationId", "dry_run", "reuse_plan", "plan_id" })
            Check(!parameters.ContainsKey(field), "Reserved argument: " + field);
        if (parameters.ContainsKey("offset") && !Equals(parameters["offset"], 0))
            Check(Option("binding") != null, "Paging requires the previous read response via --binding.");
        if (Option("binding") != null)
        {
            var prior = Parse(File.ReadAllText(Required("binding"), Utf8));
            Check(Equals(prior["ok"], true) && Equals(prior["action"], "read") &&
                  SameTarget(target, prior) && Equals(((Obj)prior["data"])["revision"], active["revision"]) &&
                  Equals(((Obj)((Obj)prior["data"])["result"])["space"], Equals(target["space"], "model") ? "Model" : active["layout"]),
                  "Previous page expired.", "STALE_READ");
        }
        parameters["document_id"] = target["documentId"];
        parameters["space"] = Equals(target["space"], "model") ? "Model" : active["layout"];
        parameters["if_revision"] = active["revision"];
        if (action == "validate") parameters["expected_insunits"] = active["insunits"];
        request["method"] = method;
        request["args"] = parameters;
        var reply = client.Call(request);
        if (!Equals(reply["ok"], true)) return reply;
        var body = (Obj)reply["data"];
        Check(Equals(body["revision"], active["revision"]), "Revision changed.", "STALE_READ");
        if (action == "validate")
        {
            string planId = (string)body["validationId"];
            Check(Equals(((Obj)body["preview"])["dry_run"], true), "Missing preview.");
            request["action"] = "apply";
            request["requestId"] = Guid.NewGuid().ToString("N");
            request["validationId"] = planId;
            SavePlan(planId, request);
            reply["commitRequestId"] = request["requestId"];
        }
        return reply;
    }

    private static int Print(Obj result)
    {
        Console.WriteLine(Encode(result));
        return Equals(result["ok"], true) ? 0 : 2;
    }

    private static int Main(string[] argv)
    {
        Console.OutputEncoding = new UTF8Encoding(false);
        Console.InputEncoding = new UTF8Encoding(false);
        CultureInfo.CurrentCulture = CultureInfo.InvariantCulture;
        PipeClient client = null;
        try
        {
            if (argv.Length == 0 || argv[0] is "help" or "--help")
                return Print(new Obj { ["ok"] = true, ["usage"] = "gcadai.exe discover|current|documents|status|capabilities|document|read|validate|apply|undo|preview|request_status [--pid N --session ID] [--path DWG] [--method NAME --input JSON_FILE] [--plan ID --approval JSON_FILE] [--source REQUEST_ID]", ["approvalMethods"] = Gated });
            string action = argv[0];
            string[] allowed = action switch
            {
                "discover" or "status" or "documents" or "capabilities" => new string[0],
                "current" => new[] { "path" },
                "read" => new[] { "path", "method", "input", "binding" },
                "document" or "validate" => new[] { "path", "method", "input" },
                "apply" => new[] { "path", "plan", "approval" },
                "undo" => new[] { "path", "source" },
                "preview" => new[] { "path", "input" },
                "request_status" => new[] { "source" },
                _ => throw new Refusal("UNSUPPORTED", "Unsupported action. Use help.")
            };
            for (int i = 1; i < argv.Length; i += 2)
            {
                Check(argv[i].StartsWith("--", StringComparison.Ordinal) && i + 1 < argv.Length, "Bad option.");
                string key = argv[i].Substring(2);
                Check((key is "pid" or "session" or "timeout" || allowed.Contains(key)) &&
                      !Options.ContainsKey(key), "Unsupported or duplicate option: " + key);
                Options.Add(key, argv[i + 1]);
            }
            int timeout = int.Parse(Option("timeout") ?? "30", CultureInfo.InvariantCulture);
            Check(timeout is >= 1 and <= 180, "Invalid timeout.");
            Obj[] endpoints = Discover(Option("pid"), Option("session"));
            if (action == "discover" || endpoints.Length != 1)
                return Print(new Obj { ["ok"] = action == "discover" && endpoints.Length > 0, ["instances"] = endpoints,
                    ["code"] = endpoints.Length == 0 ? "NO_ENDPOINT" : action == "discover" ? "OK" : "AMBIGUOUS_ENDPOINT" });
            client = new PipeClient(endpoints[0], timeout);
            return Print(Execute(client, action));
        }
        catch (Exception ex)
        {
            return Print(new Obj { ["ok"] = false, ["code"] = ex is Refusal r ? r.Code : "CLIENT_ERROR",
                ["message"] = ex.GetBaseException().Message, ["requestId"] = client?.SentWriteId ?? client?.LastId,
                ["sessionId"] = client?.SessionId, ["processId"] = client?.ProcessId,
                ["outcomeUnknown"] = client?.SentWriteId != null });
        }
        finally { client?.Dispose(); }
    }
}

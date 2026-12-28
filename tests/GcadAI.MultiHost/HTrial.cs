using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text.RegularExpressions;
using Microsoft.Win32.SafeHandles;
using GcadAI.PortableClient;
using static GcadAI.PortableClient.PipeClient;
using Obj = System.Collections.Generic.Dictionary<string, object>;

internal static class HTrial
{
    private const string Blank = "7B84A7298D7798465015FD8AEDC5214A056B885D93C7FA2F748FBDAA5706FF54";
    private static readonly string Root = Path.GetFullPath(Path.Combine(AppDomain.CurrentDomain.BaseDirectory, @"..\..\.."));
    private static readonly string Reports = Path.Combine(Root, "reports", "runs");
    private static readonly Dictionary<string, string> Opt = new();
    private static StreamWriter writer;
    private static readonly int[] Start = { 120, 230, 0 }, End = { 840, 590, 0 };

    private static void Assert(bool good, string reason)
    {
        if (!good) throw new InvalidDataException(reason);
    }
    private static void Log(string stage, object data)
    {
        writer.WriteLine(Encode(new { utc = DateTime.UtcNow.ToString("O"), stage, data }));
        writer.Flush();
    }
    private static string Get(string key) => Opt.TryGetValue(key, out string value)
        ? value : throw new ArgumentException("Missing --" + key);
    private static bool Id(object value) => value is string s && Regex.IsMatch(s, @"\A[0-9a-f]{32}\z");
    private static Obj Map(Obj row, string key) => (Obj)row[key];
    private static Obj[] Rows(Obj row, string key) => ((object[])row[key]).Cast<Obj>().ToArray();
    private static bool Yes(Obj row, string key) => Equals(row[key], true);
    private static bool No(Obj row, string key) => Equals(row[key], false);
    private static void Plain(string file)
    {
        for (string p = file; p != null; p = Path.GetDirectoryName(p))
            Assert((File.GetAttributes(p) & FileAttributes.ReparsePoint) == 0, "Redirected path.");
    }
    [StructLayout(LayoutKind.Sequential)]
    private struct FileInfoNative
    {
        public uint Attributes, C1, C2, A1, A2, W1, W2, Serial, SizeHigh, SizeLow, Links, IndexHigh, IndexLow;
    }
    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool GetFileInformationByHandle(SafeFileHandle handle, out FileInfoNative info);
    private static string Digest(string path)
    {
        Plain(path);
        using var file = File.Open(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        Assert(GetFileInformationByHandle(file.SafeFileHandle, out var info) && info.Links == 1,
            "Cannot verify a unique fixture file.");
        using var sha = SHA256.Create();
        return BitConverter.ToString(sha.ComputeHash(file)).Replace("-", "");
    }

    private sealed class Host
    {
        internal readonly string Run, Drawing, Session, Sha, Version, Ticks;
        internal readonly int Pid;
        internal Obj Target;
        internal Host(string prefix)
        {
            Run = Get(prefix + "run");
            Session = Get(prefix + "session");
            Pid = int.Parse(Get(prefix + "pid"), CultureInfo.InvariantCulture);
            Assert(Regex.IsMatch(Run, @"\Am3[A-Za-z0-9_-]{1,62}\z") && Id(Session) && Pid > 0, "Bad Lab identity.");
            string folder = Path.Combine(Root, "sandbox", "m2", Run);
            string lab = Path.Combine(folder, "lab");
            string plugin = Path.Combine(lab, "GcadAI.Plugin.dll");
            Drawing = Path.Combine(folder, "A", "同名测试.dwg");
            var startPath = Path.Combine(folder, "start.json");
            var readyPath = Path.Combine(lab, "ready.json");
            Plain(startPath);
            Plain(readyPath);
            var start = Parse(File.ReadAllText(startPath, Utf8));
            var ready = Parse(File.ReadAllText(readyPath, Utf8));
            Ticks = (string)start["start"];
            Sha = (string)start["sha"];
            Version = (string)start["version"];
            using var process = Process.GetProcessById(Pid);
            Assert(process.SessionId == WindowsSession && string.Equals(process.MainModule.FileName,
                @"C:\浩辰CAD\浩辰CAD 2026\gcad.exe", StringComparison.OrdinalIgnoreCase) &&
                process.StartTime.ToUniversalTime().Ticks.ToString(CultureInfo.InvariantCulture) == Ticks &&
                Equals(start["run"], Run) && Equals(start["pid"], Pid) && Equals(ready["pid"], Pid) &&
                Convert.ToString(ready["startTicks"], CultureInfo.InvariantCulture) == Ticks &&
                Yes(start, "controlled") && Equals(start["plugin"], plugin) && Equals(start["drawing"], Drawing) &&
                Version.StartsWith("0.3.0-m3.", StringComparison.Ordinal) && Digest(plugin) == Sha &&
                (!Opt.ContainsKey("sha") || string.Equals(Get("sha"), Sha, StringComparison.OrdinalIgnoreCase)) &&
                Digest(Drawing) == Blank, "Wrong trial, process creation time, drawing or candidate DLL.");
            Assert(Discover(Pid.ToString(CultureInfo.InvariantCulture), Session).Length == 1,
                "No unique explicitly selected test endpoint.");
        }
        internal object Identity() => new { Run, Pid, Session, Ticks, Sha, Version, Drawing, Target };
        internal PipeClient Connect()
        {
            using var proc = Process.GetProcessById(Pid);
            Assert(proc.StartTime.ToUniversalTime().Ticks.ToString(CultureInfo.InvariantCulture) == Ticks, "PID reused.");
            var c = new PipeClient(new Obj { ["processId"] = Pid, ["sessionId"] = Session }, 45);
            try
            {
                var cap = Data(c, Request("capabilities"));
                Assert(Yes(cap, "controlledWrite") && No(cap, "inspectionOnly") && No(cap, "sandboxOnly")
                    && No(cap, "autoSave") && Rows(cap, "testPaths").Length == 0, "Wrong endpoint edition.");
                return c;
            }
            catch { c.Dispose(); throw; }
        }
        internal Obj Status(PipeClient c, string pending = null)
        {
            Assert(c.SessionId == Session && c.ProcessId == Pid && Digest(Drawing) == Blank, "Binding or file drift.");
            // Check document metadata first. Do not request model or layer contents for foreign documents.
            Obj state = null;
            foreach (string action in new[] { "documents", "status" })
            {
                state = Data(c, Request(action));
                var doc = Rows(state, "documents").Single();
                var a = Map(state, "active");
                var t = Map(a, "target");
                Assert(Equals(state["pluginVersion"], Version) && Equals(t["sessionId"], Session) &&
                    Equals(t["space"], "model") && Id(t["documentId"]) && Convert.ToInt64(t["activationId"]) > 0 &&
                    Equals(t["expectedPath"], Drawing) && Equals(state["activeDatabasePath"], Drawing) &&
                    Equals(doc["documentId"], t["documentId"]) && Equals(doc["path"], Drawing) &&
                    Yes(doc, "active") && Yes(doc, "named") && No(doc, "readOnly") &&
                    Yes(a, "isActive") && Yes(a, "named") && No(a, "isReadOnly") &&
                    Equals(a["cmdActive"], 0) && Equals(a["command"], "") && Equals(a["cmdNames"], "") &&
                    Yes(a, "quiescent") && Yes(a, "editorQuiescent") && Equals(a["insunits"], 4) &&
                    Equals(a["unit"], "mm") && Yes(a, "undoRecording") && No(state, "blocked") &&
                    No(state, "dispatchStalled") && Equals(state["pendingWriteId"], pending) &&
                    Equals(a["writeEnabled"], pending == null) && (Target == null || SameTarget(t, Target)),
                    "Not the sole expected idle, writable model-space A.");
                Target ??= t;
            }
            var layers = Map(state, "summary");
            Assert(Equals(layers["currentLayer"], "0") && Convert.ToInt32(layers["layerCount"]) > 0 &&
                ((object[])layers["sample"]).Length > 0, "Missing layer evidence.");
            Log("status", new { Run, Target, pending, active = state["active"], layers,
                undoableRequestId = state["undoableRequestId"] });
            return state;
        }
        internal void Inspect(PipeClient c, string handle = null)
        {
            var q = Request("query");
            q["target"] = Target;
            var result = Data(c, q);
            var rows = Rows(result, "entities");
            Assert(Equals(result["modelCount"], rows.Length) && rows.Length == (handle == null ? 0 : 1),
                "Unexpected object count or duplicate.");
            if (handle != null)
            {
                var row = rows.Single();
                Assert(Equals(row["handle"], handle) && Equals(row["type"], "line") && Equals(row["layer"], "0")
                    && Encode(row["start"]) == Encode(Start) && Encode(row["end"]) == Encode(End),
                    "Marker was changed or redirected.");
            }
            Log("geometry", new { Run, Target, rows, revision = result["revision"] });
        }
    }

    private static Obj Send(PipeClient c, Obj request, string expected = "OK")
    {
        var reply = c.Call(request);
        Log("exchange", new { c.ProcessId, c.SessionId, requestId = request["requestId"], action = request["action"],
            code = reply["code"], committed = reply["committed"], saved = reply["saved"] });
        Assert(Equals(reply["code"], expected) && Equals(reply["ok"], expected == "OK") && No(reply, "saved") &&
            (expected == "OK" || No(reply, "committed")), "Unexpected response " + reply["code"] + ", stop without replay.");
        return reply;
    }
    private static Obj Data(PipeClient c, Obj request) => Map(Send(c, request), "data");
    private static void RejectForeign(PipeClient c, Obj current, Obj foreign)
    {
        var q = Request("query");
        q["target"] = foreign;
        Send(c, q, "STALE_SESSION");
        q = Request("query");
        q["target"] = new Obj(current) { ["documentId"] = foreign["documentId"] };
        Send(c, q, "WRONG_DOCUMENT");
    }
    private static Obj History(PipeClient c, string session, string reference)
    {
        var q = Request("request_status");
        q["sessionId"] = session;
        q["referenceId"] = reference;
        return q;
    }
    private static void Ack(PipeClient c, Obj reply)
    {
        var q = Request("acknowledge");
        q["sessionId"] = c.SessionId;
        q["referenceId"] = reply["requestId"];
        q["receipt"] = reply["receipt"];
        var data = Data(c, q);
        Assert(Yes(data, "received") && Equals(data["referenceId"], reply["requestId"]), "No verified acknowledgment.");
    }

    private static void Pair()
    {
        var a = new Host("");
        var b = new Host("other-");
        Assert(a.Pid != b.Pid && a.Session != b.Session && a.Sha == b.Sha && a.Version == b.Version &&
            !string.Equals(a.Drawing, b.Drawing, StringComparison.OrdinalIgnoreCase), "Require two distinct matching hosts.");
        using var other = b.Connect();
        var baseline = Map(b.Status(other), "active");
        Assert(Equals(baseline["dbmod"], 0), "Peer must be clean.");
        b.Inspect(other);
        void Peer()
        {
            var now = Map(b.Status(other), "active");
            Assert(Equals(now["revision"], baseline["revision"]) && Equals(now["dbmod"], 0), "Peer was modified.");
            b.Inspect(other);
        }
        Obj applied;
        string id, handle;
        using (var first = a.Connect())
        {
            Assert(Equals(Map(a.Status(first), "active")["dbmod"], 0), "Selected A must be clean.");
            a.Inspect(first);
            Assert(!Equals(a.Target["documentId"], b.Target["documentId"]), "Document identity collision.");
            RejectForeign(other, b.Target, a.Target);
            RejectForeign(first, a.Target, b.Target);
            var p = Request("validate");
            p["target"] = a.Target;
            p["coordinates"] = new { frame = "WCS", unit = "mm", angleUnit = "deg" };
            p["operations"] = new[] { new { id = "HLine", op = "line", layer = "0", start = Start, end = End } };
            var plan = Data(first, p);
            Assert(Equals(plan["modelCount"], 0) && Equals(plan["operationCount"], 1) && Id(plan["validationId"]),
                "Unexpected write scope.");
            Peer();
            var active = Map(a.Status(first), "active");
            a.Inspect(first);
            Assert(Equals(active["revision"], plan["revision"]) && Equals(active["dbmod"], 0), "Changed after preflight.");
            var job = Request("apply");
            job["target"] = a.Target;
            job["coordinates"] = p["coordinates"];
            job["operations"] = p["operations"];
            job["validationId"] = plan["validationId"];
            id = (string)job["requestId"];
            Log("dispatch_once", job);
            applied = Send(first, job);
            var data = Map(applied, "data");
            Assert(Yes(applied, "committed") && Yes(data, "verified") && Equals(data["added"], 1)
                && Equals(data["modelCount"], 1) && !applied.ContainsKey("replayed"), "Unverified original request.");
            handle = (string)Rows(data, "results").Single()["handle"];
        }
        Log("disconnected", new { requestId = id, handle });
        using var reconnected = a.Connect();
        var history = Data(reconnected, History(reconnected, a.Session, id));
        var original = Map(history, "result");
        Assert(Yes(history, "historical") && Equals(history["phase"], "done") && Equals(original["requestId"], id)
            && SameTarget(original, a.Target) && Yes(original, "committed") && No(original, "saved") &&
            Encode(original["data"]) == Encode(applied["data"]), "Original history mismatch.");
        var held = a.Status(reconnected, id);
        Assert((Convert.ToInt32(Map(held, "active")["dbmod"]) & 1) != 0, "Missing dirty bit.");
        a.Inspect(reconnected, handle);
        Peer();
        Ack(reconnected, applied);
        Assert(Equals(a.Status(reconnected)["undoableRequestId"], id), "Undo ownership expired.");
        var undo = Request("undo");
        undo["target"] = a.Target;
        undo["referenceId"] = id;
        Log("undo_once", undo);
        var restored = Send(reconnected, undo);
        Assert(Yes(restored, "committed") && Yes(Map(restored, "data"), "verified") &&
            Equals(Map(restored, "data")["modelCount"], 0), "Undo failed.");
        a.Status(reconnected, (string)undo["requestId"]);
        a.Inspect(reconnected);
        Ack(reconnected, restored);
        a.Status(reconnected);
        Peer();
        Assert(Digest(a.Drawing) == Blank && Digest(b.Drawing) == Blank, "On-disk fixture changed.");
        Log("pair_pass", new { selected = a.Identity(), peer = b.Identity(), requestId = id, handle,
            undoId = undo["requestId"], disk = Blank });
    }

    private static void Restart()
    {
        string prior = Get("prior");
        Assert(Regex.IsMatch(prior, @"\Ah3-pair-m3[A-Za-z0-9_-]{1,62}-[a-f0-9]{32}\.jsonl\z"),
            "Specify only the previous pair report filename.");
        string file = Path.Combine(Reports, prior);
        string hash = Digest(file);
        var last = Parse(File.ReadLines(file, Utf8).Last());
        Assert(Equals(last["stage"], "pair_pass"), "Pair did not complete.");
        var previous = Map(last, "data");
        var selected = Map(previous, "selected");
        var old = Map(selected, "Target");
        var a = new Host("");
        int oldPid = (int)selected["Pid"];
        string oldSession = (string)selected["Session"];
        Assert(Id(oldSession) && Id(old["documentId"]) && Id(previous["requestId"]) &&
            Equals(selected["Sha"], a.Sha) && Equals(selected["Version"], a.Version) &&
            !Equals(selected["Ticks"], a.Ticks) && a.Session != oldSession && a.Pid != (int)Map(previous, "peer")["Pid"]
            && Discover(oldPid.ToString(CultureInfo.InvariantCulture), oldSession).Length == 0,
            "Old endpoint still active, wrong replacement or changed candidate.");
        try
        {
            using var oldProcess = Process.GetProcessById(oldPid);
            Assert(!Equals(oldProcess.StartTime.ToUniversalTime().Ticks.ToString(CultureInfo.InvariantCulture), selected["Ticks"]),
                "Original host still running.");
        }
        catch (ArgumentException) { /* Original PID has exited. */ }
        using var now = a.Connect();
        var initial = Map(a.Status(now), "active");
        Assert(Equals(initial["dbmod"], 0) && !Equals(old["documentId"], a.Target["documentId"]), "Stale new binding.");
        a.Inspect(now);
        RejectForeign(now, a.Target, old);
        Send(now, History(now, oldSession, (string)previous["requestId"]), "STALE_SESSION");
        Send(now, History(now, a.Session, (string)previous["requestId"]), "UNKNOWN_REQUEST");
        var after = Map(a.Status(now), "active");
        a.Inspect(now);
        Assert(Equals(initial["revision"], after["revision"]) && Equals(after["dbmod"], 0) &&
            Digest(a.Drawing) == Blank, "Restart check changed the DWG.");
        Log("restart_pass", new { prior, prior_sha256 = hash, previous = old, current = a.Identity(),
            samePath = Equals(old["expectedPath"], a.Drawing), original = previous["requestId"] });
    }

    private static int Main(string[] args)
    {
        if (args.Length == 0 || args[0] == "--help")
        {
            Console.WriteLine("HTrial.exe pair --run m3... --pid N --session ID --other-run m3... --other-pid N --other-session ID [--sha HASH]");
            Console.WriteLine("HTrial.exe restart --run m3... --pid N --session ID --prior h3-pair-....jsonl [--sha HASH]");
            return 0;
        }
        try
        {
            bool pair = args[0] == "pair";
            Assert((pair || args[0] == "restart") && args.Length % 2 == 1, "Specify pair or restart and full options.");
            var allowed = new HashSet<string> { "run", "pid", "session", "sha" };
            if (pair) allowed.UnionWith(new[] { "other-run", "other-pid", "other-session" });
            else allowed.Add("prior");
            for (int i = 1; i < args.Length; i += 2)
            {
                Assert(args[i].StartsWith("--") && allowed.Contains(args[i].Substring(2)), "Unknown option.");
                Opt.Add(args[i].Substring(2), args[i+1]);
            }
            string run = Get("run");
            Assert(Regex.IsMatch(run, @"\Am3[A-Za-z0-9_-]{1,62}\z"), "Dedicated M3 run required.");
            Plain(Reports);
            string report = Path.Combine(Reports, $"h3-{args[0]}-{run}-{Guid.NewGuid():N}.jsonl");
            Console.WriteLine(report);
            using (writer = new StreamWriter(new FileStream(report, FileMode.CreateNew, FileAccess.Write, FileShare.Read), Utf8))
            {
                try
                {
                    if (pair) Pair(); else Restart();
                }
                catch (Exception ex) { Log("failed", new { error = ex.Message }); throw; }
            }
            Console.WriteLine("PASS " + args[0]);
            return 0;
        }
        catch (Exception ex) { Console.Error.WriteLine(ex.Message); return 1; }
    }
}

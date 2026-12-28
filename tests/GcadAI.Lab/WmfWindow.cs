using System.Text.Json;
using Gssoft.Gscad.ApplicationServices;
using App = Gssoft.Gscad.ApplicationServices.Core.Application;

namespace GcadAI.Lab;

public sealed partial class Entry
{
    private System.Windows.Forms.Timer? wmfTimer;
    private string? wmfWindowRequest;
    private string wmfWindowLog = "", wmfWindowDest = "";
    private long wmfLogOffset, wmfArmedAt;
    private int wmfWindowStage, wmfCommands;
    private bool wmfWindowFailed;
    private readonly List<string> wmfWindowEvents = [];
    private const int WmfLimitMs = 15000;

    private object WmfWindow(Document doc, string action)
    {
        if (action == "wmfrestore")
        {
            Check(wmfWindowRequest != null && ReferenceEquals(wmfOwner, doc), "WMF_NO_WINDOW");
            EndWmfWindow("finally");
            WmfGuard(doc);
            Check(WmfSample(doc).SequenceEqual(wmfIds), "WMF_CHANGED");
            bool complete = !wmfWindowFailed && wmfCommands == 2 && File.Exists(wmfWindowDest);
            wmfWindowFailed = !complete;
            if (complete) wmfWindowStage++;
            string? requestId = wmfWindowRequest;
            wmfWindowRequest = null;
            return new { requestId, complete, stage = wmfWindowStage, filedia = Sys("FILEDIA"),
                elapsedMs = Environment.TickCount64 - wmfArmedAt, events = wmfWindowEvents.ToArray() };
        }
        RequireA(doc, doc.Database);
        Check(action == "wmfarm" && pendingWmf == null && !wmfInside && wmfStage == 0 &&
            wmfFailure == null && !wmfWindowFailed && wmfWindowRequest == null && wmfTimer == null &&
            wmfWindowStage is 0 or 1, "WMF_WINDOW_STATE");
        if (wmfWindowStage == 0)
        {
            wmfOwner = doc;
            wmfDbmod = Sys("DBMOD");
            wmfInitial = Sys("FILEDIA");
            Check(wmfInitial == 1, "WMF_WINDOW_INITIAL");
            WmfGuard(doc);
            wmfIds = WmfSample(doc);
        }
        WmfGuard(doc);
        Check(WmfSample(doc).SequenceEqual(wmfIds), "WMF_WINDOW_SAMPLE");
        string scope = wmfWindowStage == 0 ? "selection" : "model";
        var root = Directory.GetParent(folder)!.FullName;
        string manifest = Path.Combine(folder, $"wmf-{scope}.request.json");
        Plain(manifest);
        Check(new FileInfo(manifest).Length is > 0 and <= 1024, "WMF_WINDOW_MANIFEST");
        using var json = JsonDocument.Parse(File.ReadAllBytes(manifest));
        var grant = json.RootElement;
        string request = grant.GetProperty("requestId").GetString()!;
        string session = grant.GetProperty("session").GetString()!;
        var handles = grant.GetProperty("handles").EnumerateArray().Select(e => e.GetString()).ToArray();
        var ids = wmfWindowStage == 0 ? wmfIds[..4] : wmfIds;
        Check(Guid.TryParseExact(request, "N", out _) && Guid.TryParseExact(session, "N", out _) &&
            grant.GetProperty("method").GetString() == "export_wmf" && grant.GetProperty("scope").GetString() == scope &&
            handles.Length == ids.Length && handles.ToHashSet().SetEquals(ids.Select(id => id.Handle.ToString())),
            "WMF_WINDOW_ID");
        wmfWindowDest = Path.Combine(root, $"O02-{scope}.wmf");
        RequireAbsent(wmfWindowDest);
        var clients = Path.Combine(root, "clients");
        Plain(clients);
        var client = Directory.GetDirectories(clients).Single();
        Plain(client);
        wmfWindowLog = Path.Combine(client, "logs", $"{Environment.ProcessId}-{session}.jsonl");
        Plain(wmfWindowLog);
        wmfLogOffset = new FileInfo(wmfWindowLog).Length;
        wmfWindowRequest = request;
        wmfWindowEvents.Clear();
        wmfCommands = 0;
        wmfArmedAt = Environment.TickCount64;
        wmfTimer = new System.Windows.Forms.Timer { Interval = WmfLimitMs };
        try
        {
            wmfTimer.Tick += WmfTimeout;
            doc.CommandWillStart += WmfStarting;
            doc.CommandEnded += WmfEnded;
            doc.CommandCancelled += WmfStopped;
            doc.CommandFailed += WmfStopped;
            wmfTimer.Start();
            App.SetSystemVariable("FILEDIA", (short)0);
            Check(Sys("FILEDIA") == 0, "WMF_WINDOW_SET");
            return new { requestId = request, scope, before = wmfInitial, during = Sys("FILEDIA"), limitMs = WmfLimitMs };
        }
        catch
        {
            wmfWindowFailed = true;
            EndWmfWindow("arm_failed");
            throw;
        }
    }

    private void WmfStarting(object sender, CommandEventArgs args)
    {
        try
        {
            string expected = wmfCommands == 0 ? "GCADAIM2APPLY" : "WMFOUT";
            wmfWindowEvents.Add("start:" + args.GlobalCommandName);
            Check(wmfCommands < 2 && string.Equals(expected, args.GlobalCommandName, StringComparison.OrdinalIgnoreCase)
                && Environment.TickCount64 - wmfArmedAt < WmfLimitMs &&
                ReferenceEquals(wmfOwner, App.DocumentManager.MdiActiveDocument) && App.DocumentManager.Count == 1 &&
                Paths.Equals(wmfOwner!.Name, fixtures["A"]) && Sys("FILEDIA") == 0, "WMF_WINDOW_COMMAND");
            Plain(wmfWindowLog);
            using var stream = File.Open(wmfWindowLog, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
            Check(stream.Length - wmfLogOffset is > 0 and <= 65536, "WMF_LOG_LIMIT");
            stream.Position = wmfLogOffset;
            using var reader = new StreamReader(stream);
            int received = 0, exports = 0;
            while (reader.ReadLine() is string line)
            {
                using var json = JsonDocument.Parse(line);
                var detail = json.RootElement.GetProperty("detail");
                var kind = json.RootElement.GetProperty("kind").GetString();
                if (kind == "received" && detail.GetProperty("action").GetString() == "apply")
                {
                    Check(detail.GetProperty("requestId").GetString() == wmfWindowRequest &&
                        detail.GetProperty("method").GetString() == "export_wmf" &&
                        Paths.Equals(detail.GetProperty("target").GetProperty("expectedPath").GetString(), fixtures["A"]) &&
                        detail.GetProperty("approvedDigest").GetString()?.Length == 64, "WMF_WINDOW_WRONG_JOB");
                    received++;
                }
                if (kind == "vector_begin")
                {
                    Check(detail.GetProperty("requestId").GetString() == wmfWindowRequest &&
                        Paths.Equals(detail.GetProperty("source").GetString(), fixtures["A"]) &&
                        Paths.Equals(detail.GetProperty("destination").GetString(), wmfWindowDest), "WMF_WINDOW_OUTPUT");
                    exports++;
                }
            }
            Check(received == 1 && exports == wmfCommands, "WMF_WINDOW_UNVERIFIED");
            wmfCommands++;
        }
        catch (Exception ex) { FailWmfWindow(DimFailure(ex)); }
    }

    private void WmfTimeout(object? sender, EventArgs e) => FailWmfWindow("timeout");
    private void WmfStopped(object sender, CommandEventArgs e) => FailWmfWindow("stopped:" + e.GlobalCommandName);

    private void WmfEnded(object sender, CommandEventArgs e)
    {
        wmfWindowEvents.Add("end:" + e.GlobalCommandName);
        if (!string.Equals(e.GlobalCommandName, "GCADAIM2APPLY", StringComparison.OrdinalIgnoreCase)) return;
        if (wmfCommands != 2 || Environment.TickCount64 - wmfArmedAt >= WmfLimitMs) wmfWindowFailed = true;
        try { EndWmfWindow("apply_ended"); }
        catch (Exception ex) { FailWmfWindow(DimFailure(ex)); }
    }

    private void FailWmfWindow(string reason)
    {
        wmfWindowFailed = true;
        try { EndWmfWindow(reason); }
        catch (Exception ex) { wmfWindowEvents.Add("restore_error:" + DimFailure(ex)); }
    }

    private void EndWmfWindow(string reason)
    {
        if (wmfWindowRequest == null) return;
        Check(thread == Environment.CurrentManagedThreadId, "WMF_THREAD");
        if (wmfTimer != null && Sys("FILEDIA") == 0) App.SetSystemVariable("FILEDIA", (short)wmfInitial);
        Check(Sys("FILEDIA") == wmfInitial, "WMF_WINDOW_RESTORE");
        if (wmfTimer == null) return;
        wmfWindowEvents.Add($"restore:{reason}:{Environment.TickCount64 - wmfArmedAt}ms");
        wmfTimer.Stop();
        wmfTimer.Dispose();
        wmfTimer = null;
        wmfOwner!.CommandWillStart -= WmfStarting;
        wmfOwner.CommandEnded -= WmfEnded;
        wmfOwner.CommandCancelled -= WmfStopped;
        wmfOwner.CommandFailed -= WmfStopped;
    }
}

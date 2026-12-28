using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.IO.Pipes;
using System.Linq;
using System.Runtime.InteropServices;
using System.Security.Principal;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using System.Web.Script.Serialization;
using Microsoft.Win32.SafeHandles;
using Obj = System.Collections.Generic.Dictionary<string, object>;

namespace GcadAI.PortableClient;

// Runs outside gcad.exe using the Windows .NET Framework. No interpreter or COM.
internal sealed class PipeClient : IDisposable
{
    internal const int MaxBytes = 16 * 1024 * 1024;
    internal static readonly UTF8Encoding Utf8 = new(false, true);
    private static readonly JavaScriptSerializer Json = new() { MaxJsonLength = MaxBytes, RecursionLimit = 32 };
    internal static Obj Parse(string data) => Json.DeserializeObject(data) as Obj ??
        throw new InvalidDataException("Expected a JSON object.");
    internal static string Encode(object data) => Json.Serialize(data);
    internal static readonly int WindowsSession = Process.GetCurrentProcess().SessionId;
    internal readonly int ProcessId;
    internal readonly string SessionId;
    private readonly NamedPipeClientStream pipe;
    private readonly int timeoutMs;
    internal string LastId { get; private set; }
    internal string SentWriteId { get; private set; }

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool GetNamedPipeServerProcessId(SafePipeHandle h, out uint processId);

    internal static Obj[] Discover(string pid, string session)
    {
        var pattern = new Regex(@"^GcadAI\.v2\." + WindowsSession + @"\.([1-9][0-9]*)\.([0-9a-f]{32})$");
        var found = new List<Obj>();
        foreach (var name in Directory.GetFiles(@"\\.\pipe\").Select(Path.GetFileName).Distinct())
        {
            var match = pattern.Match(name);
            if (!match.Success || pid != null && match.Groups[1].Value != pid ||
                session != null && match.Groups[2].Value != session ||
                !int.TryParse(match.Groups[1].Value, out var id)) continue;
            found.Add(new Obj { ["processId"] = id, ["sessionId"] = match.Groups[2].Value });
        }
        return found.ToArray();
    }

    internal PipeClient(Obj endpoint, int timeout)
    {
        ProcessId = (int)endpoint["processId"];
        SessionId = (string)endpoint["sessionId"];
        timeoutMs = checked(timeout * 1000);
        using var process = Process.GetProcessById(ProcessId);
        if (process.SessionId != WindowsSession || !process.ProcessName.Equals("gcad", StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("Not the selected GstarCAD process in this Windows session.");
        string name = string.Format(CultureInfo.InvariantCulture, "GcadAI.v2.{0}.{1}.{2}", WindowsSession, ProcessId, SessionId);
        pipe = new NamedPipeClientStream(".", name, PipeDirection.InOut, PipeOptions.Asynchronous,
            TokenImpersonationLevel.Identification);
        try
        {
            pipe.Connect(timeoutMs);
            if (!GetNamedPipeServerProcessId(pipe.SafePipeHandle, out var id) || id != ProcessId || process.HasExited)
                throw new InvalidDataException("Server process identity changed.");
        }
        catch { pipe.Dispose(); throw; }
    }

    private static T Wait<T>(Task<T> operation, Stopwatch timer, int timeout)
    {
        int remaining = timeout - (int)timer.ElapsedMilliseconds;
        if (remaining <= 0 || !operation.Wait(remaining)) throw new TimeoutException("Pipe deadline exceeded.");
        return operation.GetAwaiter().GetResult();
    }

    private byte[] Read(int n, Stopwatch timer)
    {
        if (n <= 0 || n > MaxBytes) throw new InvalidDataException("Invalid frame size.");
        var data = new byte[n];
        for (int i = 0; i < n;)
        {
            int count = Wait(pipe.ReadAsync(data, i, n - i), timer, timeoutMs);
            if (count == 0) throw new EndOfStreamException("Disconnected. Do not retry a write.");
            i += count;
        }
        return data;
    }

    internal static Obj Request(string action) => new Obj
    {
        ["version"] = 2, ["requestId"] = Guid.NewGuid().ToString("N"), ["action"] = action
    };

    internal static bool SameTarget(Obj x, Obj y) =>
        new[] { "sessionId", "documentId", "activationId", "expectedPath", "space" }
            .All(k => x.ContainsKey(k) && y.ContainsKey(k) && x[k] != null && Equals(x[k], y[k]));

    internal Obj Call(Obj request)
    {
        string action = (string)request["action"];
        LastId = (string)request["requestId"];
        byte[] body = Utf8.GetBytes(Encode(request));
        if (body.Length == 0 || body.Length > MaxBytes) throw new InvalidDataException("Request too large.");
        var frame = new byte[body.Length + 4];
        Buffer.BlockCopy(BitConverter.GetBytes(body.Length), 0, frame, 0, 4);
        Buffer.BlockCopy(body, 0, frame, 4, body.Length);
        var timer = Stopwatch.StartNew();
        if (action is "apply" or "undo") SentWriteId = LastId;
        var send = pipe.WriteAsync(frame, 0, frame.Length);
        if (!send.Wait(timeoutMs)) throw new TimeoutException("Write deadline exceeded.");
        send.GetAwaiter().GetResult();
        int length = BitConverter.ToInt32(Read(4, timer), 0);
        Obj result = Parse(Utf8.GetString(Read(length, timer)));
        if (!Equals(result["version"], 2) || !Equals(result["channel"], "dotnet") ||
            !Equals(result["sessionId"], SessionId) || !Equals(result["processId"], ProcessId) ||
            !Equals(result["action"], action) || !Equals(result["requestId"], LastId) ||
            result["ok"] is not bool || (!Equals(result["saved"], false) &&
                !(action == "apply" && request.TryGetValue("method", out var method) && method is "save" or "save_as" or "export_selection" or "export_dxf" or "export_wmf" or "plot_pdf")))
            throw new InvalidDataException("Unverified response.");
        if ((bool)result["ok"] && request.TryGetValue("target", out var target) && !SameTarget(result, (Obj)target))
            throw new InvalidDataException("Wrong response target.");
        return result;
    }

    public void Dispose() => pipe.Dispose();
}

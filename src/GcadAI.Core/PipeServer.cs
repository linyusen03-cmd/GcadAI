using System.Buffers.Binary;
using System.Diagnostics;
using System.IO.Pipes;
using System.Runtime.InteropServices;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Text.Json;
using GcadAI.Protocol;
using Microsoft.Win32.SafeHandles;

namespace GcadAI.Core;

/// <summary>Bounded, local, same-user and same-logon-session transport. No CAD API calls here.</summary>
internal sealed class PipeServer
{
    private const int Instances = 6;
    private readonly Broker _broker;
    private readonly Action<string, object> _log;
    private readonly CancellationTokenSource _stop = new();
    private readonly Task[] _workers;
    private readonly int _windowsSession;

    public string Name { get; }
    public Task Completion => Task.WhenAll(_workers);

    private readonly Action? _wake;
    public PipeServer(Broker broker, Action<string, object> log, bool test = false, Action? wake = null)
    {
        _broker = broker;
        _log = log;
        _wake = wake;
        using var process = Process.GetCurrentProcess();
        _windowsSession = process.SessionId;
        string prefix = test ? "GcadAITest" : "GcadAI";
        Name = $"{prefix}.v{Wire.Version}.{_windowsSession}.{process.Id}.{broker.Host.SessionId}";
        _workers = Enumerable.Range(0, Instances).Select(_ => Task.Run(ListenAsync)).ToArray();
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool GetNamedPipeClientSessionId(SafePipeHandle pipe, out uint sessionId);

    private NamedPipeServerStream Create()
    {
        using var account = WindowsIdentity.GetCurrent();
        var acl = new PipeSecurity();
        acl.SetAccessRuleProtection(true, false);
        acl.AddAccessRule(new PipeAccessRule(new SecurityIdentifier(WellKnownSidType.NetworkSid, null),
            PipeAccessRights.FullControl, AccessControlType.Deny));
        acl.AddAccessRule(new PipeAccessRule(account.User!, PipeAccessRights.FullControl, AccessControlType.Allow));
        return NamedPipeServerStreamAcl.Create(Name, PipeDirection.InOut, Instances, PipeTransmissionMode.Byte,
            PipeOptions.Asynchronous, 8192, 8192, acl);
    }

    private async Task ListenAsync()
    {
        var token = _stop.Token;
        while (!token.IsCancellationRequested)
        {
            try
            {
                using var pipe = Create();
                await pipe.WaitForConnectionAsync(token).ConfigureAwait(false);
                if (!GetNamedPipeClientSessionId(pipe.SafePipeHandle, out uint session) || session != _windowsSession)
                    continue;
                try { await ServeAsync(pipe, token).ConfigureAwait(false); }
                catch (Exception error) when (error is IOException or OperationCanceledException)
                {
                    // Idle expiry or a disconnected peer. Submitted writes stay in the request ledger.
                }
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested) { break; }
            catch (Exception error)
            {
                _log("pipe_error", new { type = error.GetType().Name, error.Message });
                // Do not spin or flood host logs on persistent ACL or platform failures.
                if (error is not IOException) break;
                try { await Task.Delay(1000, token).ConfigureAwait(false); }
                catch (OperationCanceledException) { break; }
            }
        }
    }

    private async Task ServeAsync(NamedPipeServerStream pipe, CancellationToken stop)
    {
        var header = new byte[4];
        while (!stop.IsCancellationRequested)
        {
            byte[] body;
            using (var input = CancellationTokenSource.CreateLinkedTokenSource(stop))
            {
                input.CancelAfter(TimeSpan.FromSeconds(90));
                await pipe.ReadExactlyAsync(header, input.Token).ConfigureAwait(false);
                int size = BinaryPrimitives.ReadInt32LittleEndian(header);
                if (size is <= 0 or > Wire.MaxBytes) return;
                body = new byte[size];
                await pipe.ReadExactlyAsync(body, input.Token).ConfigureAwait(false);
            }

            var reply = await DispatchAsync(body, stop).ConfigureAwait(false);
            using var output = CancellationTokenSource.CreateLinkedTokenSource(stop);
            output.CancelAfter(TimeSpan.FromSeconds(5));
            BinaryPrimitives.WriteInt32LittleEndian(header, reply.Length);
            await pipe.WriteAsync(header, output.Token).ConfigureAwait(false);
            await pipe.WriteAsync(reply, output.Token).ConfigureAwait(false);
        }
    }

    private async Task<byte[]> DispatchAsync(byte[] body, CancellationToken stop)
    {
        var request = new Request(Wire.Version, "", "");
        Response reply;
        try
        {
            using var document = JsonDocument.Parse(body, new JsonDocumentOptions { MaxDepth = Wire.Json.MaxDepth });
            var root = document.RootElement;
            if (root.ValueKind == JsonValueKind.Object
                && root.TryGetProperty("requestId", out var id) && id.ValueKind == JsonValueKind.String
                && Wire.IsId(id.GetString()) && root.TryGetProperty("action", out var action)
                && action.ValueKind == JsonValueKind.String && Wire.IsId(action.GetString()))
                request = new(Wire.Version, id.GetString()!, action.GetString()!);
            request = Wire.Parse(root);
        }
        catch (Exception error) when (error is Rejection or JsonException or InvalidOperationException)
        {
            var problem = error as Rejection;
            reply = _broker.Host.Reply(request, code: problem?.Code ?? "BAD_REQUEST",
                message: problem?.Message ?? "JSON 请求格式无效。");
            return JsonSerializer.SerializeToUtf8Bytes(reply, Wire.Json);
        }
        var elapsed = Stopwatch.StartNew();
        if (request.Retain) _log("received", new
        {
            request.RequestId,
            request.Action,
            request.Method,
            request.Target,
            request.ValidationId,
            approvedDigest = request.Approval?.PreviewDigest
        });
        var pending = _broker.Submit(request);
        // A single bounded wake-up path for queued work. No host objects or command input.
        if (_wake != null)
        {
            for (int n = 0; n < 125 && !pending.IsCompleted && _broker.Pending != null && !stop.IsCancellationRequested; n++)
            {
                _wake();
                await Task.WhenAny(pending, Task.Delay(40, stop)).ConfigureAwait(false);
            }
        }
        reply = await pending.WaitAsync(stop).ConfigureAwait(false);
        _log("response", new
        {
            reply.RequestId,
            reply.Action,
            reply.DocumentId,
            reply.ExpectedPath,
            reply.Code,
            reply.Committed,
            reply.Saved,
            elapsedMs = elapsed.ElapsedMilliseconds
        });
        return Encode(_broker.Host, request, reply);
    }

    internal static byte[] Encode(Identity host, Request request, Response reply)
    {
        try
        {
            var bytes = JsonSerializer.SerializeToUtf8Bytes(reply, Wire.Json);
            if (bytes.Length <= Wire.MaxBytes) return bytes;
            return JsonSerializer.SerializeToUtf8Bytes(host.Reply(request, committed: reply.Committed,
                code: "RESULT_LIMIT", message: "返回内容超过限制，请缩小查询范围。"), Wire.Json);
        }
        catch (Exception error) when (error is JsonException or NotSupportedException or ArgumentException
            or InvalidOperationException)
        {
            return JsonSerializer.SerializeToUtf8Bytes(host.Reply(request, committed: reply.Committed,
                code: "ENCODING_FAILED", message: "结果无法编码，请核对现场。"), Wire.Json);
        }
    }

    public void Stop()
    {
        _broker.Stop();
        _stop.Cancel();
    }
}

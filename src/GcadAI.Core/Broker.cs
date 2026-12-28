using GcadAI.Protocol;

namespace GcadAI.Core;

// One host lane. Control requests never wait on the CAD thread.
internal sealed class Broker(Identity host, TimeSpan? queueLimit = null, bool inspectionOnly = false,
    bool extended = false, FixtureScope? scope = null)
{
    private string? ScopedPath(string? method) => method switch
    {
        "isolate_block" => scope?.IsolationPath,
        "update_shared_definition" => scope?.SharedPath,
        "erase_markers" => scope?.ErasePath,
        _ => null
    };

    private static bool Restricted(string? method) =>
        method is "isolate_block" or "update_shared_definition" or "erase_markers";

    private bool MethodAllowed(string method) => Host.Controlled
        ? method is "create_entities_batch" or "update_entities_batch" or "create_layers_batch" or
            "update_layers_batch" or "create_group" or "update_group" or "isolate_block"
            or "create_table" or "update_table" or "copy_table"
            or "create_block" or "copy_block" or "switch_blocks"
            or "update_viewport"
        : !(Restricted(method) || Wire.ApprovalMethods.Contains(method)) || ScopedPath(method) != null;

    private static readonly string[] InspectionActions = ["capabilities", "discover", "documents", "status"];
    private const int MaxRetained = 256;
    private readonly object _gate = new();
    private readonly Dictionary<string, (string Digest, Job Job)> _history = new();
    private readonly TimeSpan _queueLimit = queueLimit ?? TimeSpan.FromSeconds(6);
    private Job? _active;
    private Job? _unconfirmed;
    private bool _stopped;
    private bool _blocked;

    public Identity Host { get; } = host;
    public bool InspectionOnly { get; } = inspectionOnly;
    public bool Blocked
    {
        get
        {
            lock (_gate)
            {
                if (_active is { Completion.IsCompletedSuccessfully: true }
                    && _active.Completion.Result is { Ok: false, Committed: not false }) _blocked = true;
                return _blocked;
            }
        }
    }
    public Job? Pending { get { lock (_gate) return _active is { Phase: "queued" } ? _active : null; } }

    // A different client must not submit a fresh batch after a lost success reply.
    public string? PendingWriteId
    {
        get
        {
            lock (_gate)
            {
                if (_unconfirmed is { Completion.IsCompletedSuccessfully: true }
                    && _unconfirmed.Completion.Result.Committed == false) _unconfirmed = null;
                return _unconfirmed?.Request.RequestId;
            }
        }
    }

    public Task<Response> Submit(Request r)
    {
        Task<Response> Reject(string code, string message) =>
            Task.FromResult(Host.Reply(r, code: code, message: message));

        Task<Response> RejectOperation(string code, string message)
        {
            if (!r.Retain) return Reject(code, message);
            var declined = new Job(Host, r);
            declined.RejectBeforeStart(code, message);
            _history.Add(r.RequestId, (r.Fingerprint(), declined));
            return declined.Completion;
        }

        lock (_gate)
        {
            if (_stopped) return Reject("STOPPED", "服务已停止。");
            if (InspectionOnly && !InspectionActions.Contains(r.Action) && !(extended && r.BoundRead))
                return Reject("INSPECTION_ONLY", extended ? "普通发布包仅允许状态、图元查询和变化订阅。"
                    : "本次接入仅允许读取文档状态与图层摘要。");
            if (!extended && (r.Method != null || r.BoundRead))
                return Reject("UNSUPPORTED", "当前会话不支持扩展操作。");
            if (_history.TryGetValue(r.RequestId, out var old))
            {
                if (old.Digest != r.Fingerprint()) return Reject("ID_CONFLICT", "该编号已用于不同内容。");
                if (old.Job.Completion.IsCompleted)
                    return Task.FromResult(old.Job.Completion.Result with { Replayed = true });
                return Task.FromResult(Host.Reply(r, new { phase = old.Job.Phase },
                    committed: r.Mutates ? null : false, code: "IN_PROGRESS",
                    message: "原任务尚在进行，请按原编号查询。"));
            }
            if (r.Action is "cancel" or "request_status" or "acknowledge" or "verification_failed")
            {
                if (r.SessionId != Host.SessionId) return Reject("STALE_SESSION", "原会话已失效。");
                Job? job = _active?.Request.RequestId == r.ReferenceId ? _active :
                    _history.TryGetValue(r.ReferenceId!, out var item) ? item.Job : null;
                if (job == null) return Reject("UNKNOWN_REQUEST", "没有原请求记录，不可据此重放。");
                bool accepted = r.Action == "cancel" && job.Cancel();
                var phase = job.Phase;
                if (r.Action is "acknowledge" or "verification_failed")
                {
                    if (phase != "done" || job.Completion.Result.Receipt is not { } receipt || receipt != r.Receipt)
                        return Reject("BAD_RECEIPT", "写入回执与原结果不符。");
                    if (r.Action == "verification_failed")
                    {
                        _blocked = true;
                        return Task.FromResult(Host.Reply(r, new { r.ReferenceId, blocked = true }));
                    }
                    if (Blocked) return Reject("WRITE_BLOCKED", "已进入人工复核状态，禁止通过回执解除。");
                    if (job == _unconfirmed) _unconfirmed = null;
                    return Task.FromResult(Host.Reply(r, new { r.ReferenceId, received = true }));
                }
                return Task.FromResult(Host.Reply(r, new
                {
                    r.ReferenceId,
                    phase,
                    historical = phase == "done",
                    cancelAccepted = accepted,
                    result = phase == "done" ? job.Completion.Result : null
                }));
            }
            if (r.Action == "capabilities")
                return Task.FromResult(Host.Reply(r, new
                {
                    actions = InspectionOnly ? extended ? [.. InspectionActions, "read", "subscribe", "changes"]
                        : InspectionActions : Wire.Actions.Where(x => x switch
                        {
                            "export_copy" => !Host.Controlled && scope?.CopySource != null,
                            "document" => Host.Controlled && extended,
                            _ => true
                        }).ToArray(),
                    documentMethods = extended && Host.Controlled && !InspectionOnly ? Wire.DocumentMethods : [],
                    methods = !extended ? Array.Empty<string>() : InspectionOnly ? Wire.Reads :
                        Wire.Reads.Concat(Wire.Writes.Where(MethodAllowed)).ToArray(),
                    approvalMethods = extended && !InspectionOnly && Host.Controlled ? Wire.ApprovalMethods : [],
                    isolationPath = scope?.IsolationPath,
                    sharedPath = scope?.SharedPath,
                    erasePath = scope?.ErasePath,
                    copyDestination = scope?.CopyDestination,
                    prompts = InspectionOnly ? Array.Empty<string>() : Wire.Prompts,
                    maxCreate = extended && !InspectionOnly ? 50000 : 0,
                    maxUpdate = extended && !InspectionOnly ? 10000 : 0,
                    maxBlockReferences = extended && !InspectionOnly ? BlockLimits.References : 0,
                    maxBlockAttributes = extended && !InspectionOnly ? BlockLimits.Attributes : 0,
                    Host.TestPaths,
                    Host.ClientDirectory,
                    protocol = Wire.Version,
                    operations = InspectionOnly ? Array.Empty<string>() : new[] { "line", "setLine", "dimAligned" },
                    Wire.MaxOperations,
                    Wire.MaxBytes,
                    sandboxOnly = !InspectionOnly && !Host.Controlled,
                    controlledWrite = !InspectionOnly && Host.Controlled,
                    autoSave = false,
                    InspectionOnly,
                    blocked = Blocked,
                    PendingWriteId
                }));
            if (r.Target != null && r.Target.SessionId != Host.SessionId)
                return Reject("STALE_SESSION", "会话已失效。");
            if (r.Retain && _history.Count >= MaxRetained)
                return Reject("HISTORY_FULL", "本次会话已达记录上限，拒绝淘汰旧写记录。");
            bool special = r.Method != null && Wire.ApprovalMethods.Contains(r.Method);
            if (r.Action == "document" && (!Host.Controlled || !extended || !Wire.DocumentMethods.Contains(r.Method)))
                return RejectOperation("SCOPE_DENIED", "当前会话不允许显式文档操作。");
            if (Host.Controlled && (r.Action == "export_copy" ||
                ((r.Action is "validate" or "apply") && r.Method != null && !MethodAllowed(r.Method) && !special)))
                return RejectOperation("SCOPE_DENIED", "超出受控版已核验范围。");
            if (!Host.Controlled && special && r.Method != "update_shared_definition")
                return RejectOperation("SCOPE_DENIED", "该操作只在单次授权的受控版提供。");
            if (special && Host.Controlled && r.Action == "apply" && r.Approval == null)
                return RejectOperation("APPROVAL_REQUIRED", "该操作默认关闭，请先核对预检范围并单独授权。");
            if (r.Approval != null && !(Host.Controlled && special && r.Action == "apply"))
                return RejectOperation("APPROVAL_MISMATCH", "授权与请求类型不符。");
            if (!Host.Controlled && Restricted(r.Method) && (ScopedPath(r.Method) is not { } granted || r.Target?.ExpectedPath != granted))
                return RejectOperation("SCOPE_DENIED", "超出本次测试明确授权的操作或目标。");
            if (r.Action == "export_copy" && (scope?.CopySource == null || r.Target?.ExpectedPath != scope.CopySource))
                return RejectOperation("SCOPE_DENIED", "没有针对本组 D、G 测试副本的独立另存授权。");
            if (_active is { Completion.IsCompleted: false })
                return RejectOperation("BUSY", "上一任务尚未完成。本请求未执行，已记录拒绝结果。");
            if (Blocked && (r.Mutates || r.Action is "validate" or "export_copy" or "preview" or "document"))
                return RejectOperation("WRITE_BLOCKED", "提交或复核异常，本会话停止写入。");
            if (PendingWriteId is { } prior && (r.Mutates || r.Action is "validate" or "export_copy" or "preview" or "document"))
                return RejectOperation("RECEIPT_PENDING", $"请核对原编号 {prior} 并在原图完成复核。");

            var next = new Job(Host, r);
            if (r.Mutates) _unconfirmed = next;
            if (r.Retain) _history.Add(r.RequestId, (r.Fingerprint(), next));
            _active = next;
            _ = ExpireAsync(next);
            return next.Completion;
        }
    }

    private async Task ExpireAsync(Job job)
    {
        await Task.Delay(_queueLimit).ConfigureAwait(false);
        lock (_gate)
            if (job == _active && job.Phase == "queued") job.Cancel("QUEUE_TIMEOUT");
    }

    public void Stop()
    {
        lock (_gate)
        {
            _stopped = true;
            _active?.Cancel("STOPPED");
        }
    }
}

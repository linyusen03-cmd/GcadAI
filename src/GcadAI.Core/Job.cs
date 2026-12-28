using GcadAI.Protocol;

namespace GcadAI.Core;

internal sealed class PreviewStateException(Exception reason)
    : Exception("原生预览后无法确认图纸环境未变化，停止后续写入和预览。", reason);

internal sealed class Job(Identity host, Request request)
{
    private readonly object _gate = new();
    private readonly TaskCompletionSource<Response> _completion =
        new(TaskCreationOptions.RunContinuationsAsynchronously);
    private bool _cancel;
    private bool? _committed = false;
    private string _phase = "queued";

    public Request Request { get; private set; } = request;
    public Identity Host { get; } = host;
    public Task<Response> Completion => _completion.Task;
    public string Phase { get { lock (_gate) return _phase; } }

    public bool TryStart()
    {
        lock (_gate)
        {
            if (_phase != "queued") return false;
            _phase = "running";
            return true;
        }
    }

    public bool Cancel(string reason = "CANCELLED")
    {
        lock (_gate)
        {
            if (_phase == "queued")
            {
                Finish(Host.Reply(Request, code: reason, message: "任务未执行。"));
                return true;
            }
            if (_phase != "running") return false;
            _cancel = true;
            return true;
        }
    }

    public void RejectBeforeStart(string code, string message)
    {
        lock (_gate)
        {
            if (_phase != "queued") throw new InvalidOperationException("Job has already started.");
            Finish(Host.Reply(Request, code: code, message: message));
        }
    }

    public void CheckCancellation()
    {
        lock (_gate)
            Rejection.Require(!_cancel, "CANCELLED", "已请求取消，未提交。");
    }

    public void BeginDocument()
    {
        lock (_gate)
        {
            CheckCancellation();
            if (_phase != "running" || Request.Action != "document")
                throw new InvalidOperationException("Unexpected document operation");
            _phase = "switching";
        }
    }

    public void BeginExport()
    {
        lock (_gate)
        {
            CheckCancellation();
            _phase = "exporting";
        }
    }

    // This is the linearization point for cancel vs. commit.
    public void BeginCommit()
    {
        lock (_gate)
        {
            CheckCancellation();
            if (_phase != "running") throw new InvalidOperationException("Unexpected job state");
            _phase = "committing";
            _committed = null;
        }
    }

    public void MarkCommitted()
    {
        lock (_gate)
        {
            if (_phase != "committing") throw new InvalidOperationException("Unexpected commit state");
            _committed = true;
            _phase = "verifying";
        }
    }

    public void Run(Func<Job, object> action, Action<Exception> log)
    {
        if (!TryStart()) return;
        object? result = null;
        string code = "OK", message = "";
        try
        {
            result = action(this);
            CheckCancellation();
            if (Request.Mutates && _committed != true)
                throw new InvalidOperationException("Missing commit confirmation");
        }
        catch (Exception error)
        {
            if (error is not Rejection || _committed != false) log(error);
            if (Request.Action == "export_copy" && Phase == "exporting")
            {
                // The original drawing is never saved. A staged file or the new copy may exist.
                lock (_gate)
                {
                    Finish(Host.Reply(Request, committed: null, code: "EXPORT_UNKNOWN",
                        message: "文件输出未完成核验。保留原 DWG、暂存件与目标路径，禁止重发。" + error.Message));
                }
                return;
            }
            if (error is TransactionCleanupException && _committed == false) _committed = null;
            if (error is PreviewStateException) _committed = null;
            if (Request.FileOperation && _committed != false)
            {
                lock (_gate)
                {
                    Finish(Host.Reply(Request, committed: _committed,
                        code: _committed == true ? "SAVE_VERIFY_FAILED" : "SAVE_UNKNOWN",
                        message: "保存未完成核验。已停写，请核对原请求、源文件、备份及输出路径，禁止重放。" + error.Message));
                }
                return;
            }
            (code, message) = _committed switch
            {
                null when error is PreviewStateException => ("PREVIEW_STATE_UNKNOWN", error.Message),
                true => ("VERIFY_FAILED", "已提交、复核失败。停止写入，保留现场。"),
                null when error is TransactionCleanupException =>
                    ("ROLLBACK_UNKNOWN", "事务清理失败，无法确认是否回滚，停止写入。"),
                null when Request.Action == "undo" =>
                    ("UNDO_UNKNOWN", "未能确认原生 U 的最终效果。停止写入，禁止再次撤销。"),
                null => ("COMMIT_UNKNOWN", "提交结果未知。停止写入，禁止重放。"),
                _ when error is Rejection r => (r.Code, r.Message),
                _ => ("HOST_ERROR", "宿主执行出错，请查看本地日志并核对现场。")
            };
        }
        lock (_gate)
        {
            if (_cancel && code == "OK") (code, message) = ("CANCELLED", "任务取消。");
            var response = Host.Reply(Request, result, _committed, code, message);
            if (_committed == true && code == "OK")
                response = response with { Receipt = Guid.NewGuid().ToString("N") };
            Finish(response);
        }
    }

    private void Finish(Response result)
    {
        _phase = "done";
        // The broker already retained the request digest. Do not keep large input arrays in history.
        if (Request.Args.HasValue || Request.Options.HasValue)
            Request = Request with { Args = null, Options = null };
        _completion.TrySetResult(result);
    }
}

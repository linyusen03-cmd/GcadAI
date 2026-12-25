using GcadAI.Protocol;

namespace GcadAI.Core;

// Host thread only. A cancelled command can still arrive, so retain the original slot
// until its callback drains. Reusing it could let a stale callback run a new batch.
internal sealed class CommandSlot
{
    private (Job Job, string Name)? _current;

    public bool IsWaiting(Job job) => _current?.Job == job;
    public bool IsQueued(string name) => _current is { } c && c.Name == name && c.Job.Phase == "queued";
    public bool IsStalled => _current?.Job.Completion.IsCompleted == true;

    public void Schedule(Job job, string name, Action<string> send)
    {
        Rejection.Require(_current == null, "DISPATCH_PENDING",
            "宿主未返回上次命令。暂停调度，检查 CAD 并在必要时重启隔离测试进程。");
        _current = (job, name);
        try { send(name); }
        catch (Exception)
        {
            // The host might have enqueued the command before signalling failure.
            job.Cancel("DISPATCH_UNKNOWN");
            throw;
        }
    }

    public Job? Take(string name)
    {
        if (_current is not { } slot || slot.Name != name) return null;
        _current = null;
        return slot.Job.Phase == "queued" ? slot.Job : null;
    }

    public void Invalidate() => _current?.Job.Cancel("WRONG_DOCUMENT");
}

using GcadAI.Protocol;

namespace GcadAI.Core;

// A native command may arrive after its document closes. Its unique argument must
// match the dispatch, even when two consecutive invocations have the same name.
internal sealed class CommandSlot
{
    private (Job Job, string Name, string Ticket)? _current;

    public bool IsWaiting(Job job) => _current?.Job == job;
    public bool HasCommand(string name) => _current?.Name == name;
    public bool IsQueued(string name) => _current is { } c && c.Name == name && c.Job.Phase == "queued";
    public bool IsStalled => _current?.Job.Completion.IsCompleted == true;

    public void Schedule(Job job, string name, Action<string> send)
    {
        Rejection.Require(_current == null, "DISPATCH_PENDING",
            "宿主未返回上次命令。暂停调度，检查 CAD 并在必要时重启隔离测试进程。");
        string ticket = "GC" + Guid.NewGuid().ToString("N");
        _current = (job, name, ticket);
        try { send(name + " " + ticket); }
        catch (Exception)
        {
            // The host might have enqueued the command before signalling failure.
            job.Cancel("DISPATCH_UNKNOWN");
            throw;
        }
    }

    public Job? Take(string name, string? ticket)
    {
        if (_current is not { } slot || slot.Name != name
            || !string.Equals(slot.Ticket, ticket, StringComparison.Ordinal)) return null;
        _current = null;
        return slot.Job.Phase == "queued" ? slot.Job : null;
    }

    public void Invalidate() => _current?.Job.Cancel("WRONG_DOCUMENT");

    public void Closed(string documentId)
    {
        if (_current is not { } c || c.Job.Request.Target?.DocumentId != documentId) return;
        Invalidate();
        _current = null;
    }
}

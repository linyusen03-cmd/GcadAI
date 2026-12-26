using GcadAI.Protocol;

namespace GcadAI.Core;

/// <summary>One-shot permission for the last verified edit in the current document lifetime.</summary>
internal sealed class UndoGuard
{
    private sealed record Entry(Job Owner, string? Before, string? After, long? CheckedRevision);
    private Entry? _entry;
    private long? _revision;

    public string? Candidate(long revision) =>
        _revision == revision ? _entry?.Owner.Request.RequestId : null;

    public void ObserveUnit(string unit)
    {
        if (_entry != null && _entry.Owner.Request.Coordinates?.Unit != unit) Clear();
    }

    public void Clear()
    {
        _entry = null;
        _revision = null;
    }

    public void Record(Job job, Snapshot before, Snapshot after, long? revision = null)
    {
        Clear();
        string original = Wire.Digest(before);
        string updated = Wire.Digest(after);
        if (original != updated) _entry = new Entry(job, original, updated, revision);
    }

    public void RecordExternal(Job job, long revision)
    {
        Clear();
        _entry = new Entry(job, null, null, revision);
    }

    public void ExecuteExternal(Job job, Func<long> revision, Func<bool> unchanged, Action confirm,
        Action runNative, Func<bool> restored)
    {
        Check(job.Request, revision());
        Rejection.Require(_entry is { Before: null, After: null } && unchanged(),
            "STALE_UNDO", "回读结果已变化或缺少本次写入证据。");
        confirm();
        Check(job.Request, revision());
        Clear();
        job.BeginCommit();
        runNative();
        if (!restored()) throw new InvalidOperationException("U 未恢复原始对象状态。");
        job.MarkCommitted();
    }

    // Do not absorb unrelated changes during the interval from verification to the next idle.
    public void OnIdle(long revision)
    {
        if (_entry == null || _revision.HasValue) return;
        if ((!_entry.CheckedRevision.HasValue || _entry.CheckedRevision == revision) &&
            _entry.Owner.Completion is { IsCompletedSuccessfully: true, Result.Ok: true, Result.Committed: true })
            _revision = revision;
        else Clear();
    }

    public void Check(Request undo, long revision)
    {
        Rejection.Require(_entry != null && _revision == revision
            && _entry.Owner.Request.Target == undo.Target
            && undo.ReferenceId == _entry.Owner.Request.RequestId,
            "STALE_UNDO", "仅允许撤销本会话中最近一次已核验的插件写入，期间不能有其他命令或变更。");
    }

    public object Execute(Job job, Func<long> revision, Func<Snapshot> read, Action confirm, Action runNative)
    {
        Check(job.Request, revision());
        var entry = _entry!;
        var current = read();
        Rejection.Require(Wire.Digest(current) == entry.After, "STALE_UNDO", "当前图与上次写入后的快照不符。");
        confirm();
        Check(job.Request, revision());
        Clear();
        job.BeginCommit();
        runNative();
        var restored = read();
        if (Wire.Digest(restored) != entry.Before)
            throw new InvalidOperationException("Native U did not reproduce the recorded model.");
        job.MarkCommitted();
        return new { undone = true, job.Request.ReferenceId, modelCount = restored.Entities.Count, verified = true };
    }
}

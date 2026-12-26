namespace GcadAI.Tracking;

internal sealed record ObjectChange(string Handle, string Kind);
internal sealed record ChangeBatch(long Sequence, string Source, string? RequestId, ObjectChange[] Objects);
internal sealed record ChangePage(string DocumentId, long Sequence, bool RequiresReread, string? Reason,
    ChangeBatch[] Changes);
internal enum Signal { Before, Add, Modify, Delete }

// Host-thread only. No DBObjects or ObjectIds survive a notification.
internal sealed class ChangeJournal(string documentId, int capacity = 128, int objectLimit = 1024)
{
    private sealed class Candidate(bool absent, string? fingerprint)
    {
        public bool Absent { get; } = absent;
        public string? Fingerprint { get; } = fingerprint;
        public Signal Last { get; set; } = Signal.Before;
    }

    private readonly Queue<ChangeBatch> _history = new();
    private readonly Dictionary<string, Candidate> _pending = new(StringComparer.OrdinalIgnoreCase);
    private readonly Stack<(string Name, string Source)> _commands = new();
    private long _floor;
    private string _reason = "expired";
    private string _source = "manual";
    private bool _sourceSeen;
    private string? _request;
    private bool _jobRunning;
    private bool _verified;
    private bool _ended;
    private bool _failed;

    public long Sequence { get; private set; }
    public bool AwaitingRead => _ended && !_jobRunning && _commands.Count == 0;
    public bool MissingEnd => !_jobRunning && _commands.Count != 0;
    private long Generation { get; set; }

    public ChangePage Changes(string requestedId, long since)
    {
        var reason = requestedId != documentId ? "document_changed"
            : since < 0 || since > Sequence ? "invalid_cursor"
            : since < _floor ? _reason
            : _jobRunning || _commands.Count != 0 || _pending.Count != 0 || _verified ? "pending" : null;
        return new(documentId, Sequence, reason != null, reason,
            reason == null ? _history.Where(batch => batch.Sequence > since).ToArray() : []);
    }

    private void ResetBatch()
    {
        _pending.Clear();
        _request = null;
        _source = "manual";
        _sourceSeen = false;
        _verified = _ended = _failed = false;
        Generation++;
    }

    public void Gap(string reason)
    {
        _history.Clear();
        _floor = ++Sequence;
        _reason = reason;
        ResetBatch();
        _commands.Clear();
        _jobRunning = false;
    }

    public void Start(string name)
    {
        if (_ended && !_jobRunning)
        {
            if (_pending.Count > 0 || _verified) Gap("missed_boundary");
            else ResetBatch();
        }
        // The editor reports nested U/REDO inside a third-party command. Attribute
        // the signals to the native operation actually changing the objects.
        var source = name.TrimStart('_', '.').ToUpperInvariant() switch
        {
            "U" or "UNDO" => "undo",
            "REDO" or "MREDO" => "redo",
            _ => _commands.TryPeek(out var parent) ? parent.Source : "manual"
        };
        _commands.Push((name, source));
    }

    public void End(string name, bool succeeded)
    {
        if (!_commands.TryPop(out var expected) || !string.Equals(name, expected.Name, StringComparison.OrdinalIgnoreCase))
        {
            Gap("command_order");
            return;
        }
        _failed |= !succeeded;
        if (_commands.Count != 0 || _jobRunning) return;
        if (_failed && (_pending.Count != 0 || _verified)) Gap("command_incomplete");
        else if (_pending.Count == 0 && !_verified) ResetBatch();
        else _ended = true;
    }

    public void BeforeJob(string requestId, bool undo)
    {
        if (_jobRunning || _verified || _pending.Count != 0) Gap("job_overlap");
        _request = requestId;
        _source = undo ? "undo" : "plugin";
        _jobRunning = true;
        _ended = false;
    }

    public void AfterJob(bool? committed, bool verified)
    {
        if (!_jobRunning || committed == null || (committed.Value && !verified))
        {
            Gap("outcome_unknown");
            return;
        }
        _jobRunning = false;
        if (!committed.Value) ResetBatch(); // Confirmed abort, not a cancellation request.
        else _verified = true;
        _ended = _verified && _commands.Count == 0;
    }

    public void Observe(string handle, Signal signal, string? before = null)
    {
        if (!_jobRunning && _commands.Count == 0)
        {
            Gap("unscoped_event");
            return;
        }
        if (!_pending.TryGetValue(handle, out var candidate))
        {
            if (_pending.Count >= objectLimit || string.IsNullOrWhiteSpace(handle) || handle == "0")
            {
                Gap("untrackable_event");
                return;
            }
            candidate = new Candidate(signal == Signal.Add, before);
            _pending.Add(handle, candidate);
        }
        if (signal != Signal.Before)
        {
            candidate.Last = signal;
            if (!_jobRunning && !_verified && _commands.TryPeek(out var scope))
            {
                // Mixed edits in one external command are not a pure undo/redo.
                _source = _sourceSeen && _source != scope.Source ? "manual" : scope.Source;
                _sourceSeen = true;
            }
        }
        Generation++;
    }

    // A null read result means *verified absent*. Invalid IDs and failed reads must throw.
    public void Flush(Func<string, string?> read)
    {
        if (!AwaitingRead) return;
        long generation = Generation;
        var changes = new List<ObjectChange>();
        try
        {
            foreach (var (handle, candidate) in _pending)
            {
                string? after = read(handle);
                if (generation != Generation) throw new InvalidOperationException();
                if (candidate.Last == Signal.Before)
                {
                    if (after != null && after == candidate.Fingerprint) continue;
                    Gap("missing_events");
                    return;
                }
                if ((after == null) != (candidate.Last == Signal.Delete))
                {
                    Gap("event_read_mismatch");
                    return;
                }
                if (candidate.Absent && after == null) continue; // Temporary creation, net absent.
                if (!candidate.Absent && after != null &&
                    (candidate.Fingerprint == null || after == candidate.Fingerprint))
                {
                    // A partial fingerprint cannot prove that all properties stayed equal.
                    Gap("unproved_modification");
                    return;
                }
                changes.Add(new(handle, after == null ? "deleted" : candidate.Absent ? "added" : "modified"));
            }
        }
        catch (Exception) { Gap("read_failed"); return; }
        if (_verified && changes.Count == 0)
        {
            Gap("missing_events");
            return;
        }
        if (changes.Count != 0)
        {
            _history.Enqueue(new(++Sequence, _source, _request, changes.ToArray()));
            if (_history.Count > capacity)
            {
                _floor = _history.Dequeue().Sequence;
                _reason = "expired";
            }
        }
        ResetBatch();
    }
}

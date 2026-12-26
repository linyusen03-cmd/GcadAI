namespace GcadAI.Core;

/// <summary>Host-thread document lifetimes. An activation is a lease, not a drawing revision.</summary>
internal sealed class DocumentRegistry<T>(Action invalidated) where T : class
{
    internal sealed class Entry
    {
        public string Id { get; } = Guid.NewGuid().ToString("N");
        public long Revision { get; set; }
        public long Activation { get; set; }
        public string? Path { get; set; }
    }

    private readonly Dictionary<T, Entry> _opened = new(ReferenceEqualityComparer.Instance);
    private T? _active;
    public long Sequence { get; private set; }
    public bool IsActive(T doc) => ReferenceEquals(_active, doc);

    // Merely listing a background document must never implicitly activate it.
    public Entry Open(T doc)
    {
        if (!_opened.TryGetValue(doc, out var entry))
        {
            _opened.Add(doc, entry = new());
            Sequence++;
        }
        return entry;
    }

    public void Leave(T doc)
    {
        if (!IsActive(doc)) return;
        _active = null;
        _opened[doc].Activation = 0;
        Sequence++;
        invalidated();
    }

    public void Close(T doc)
    {
        Leave(doc);
        if (_opened.Remove(doc)) Sequence++;
    }

    public void Activate(T doc)
    {
        if (IsActive(doc)) return;
        if (_active != null) Leave(_active);
        var entry = Open(doc);
        _active = doc;
        entry.Activation = ++Sequence;
    }

    // Events may run while a drawing is still being created. Read names only in a stable callback.
    public Entry Observe(T doc, string path)
    {
        Activate(doc);
        var entry = _opened[doc];
        if (entry.Path != null && !string.Equals(entry.Path, path, StringComparison.OrdinalIgnoreCase))
        {
            Leave(doc);
            Activate(doc);
        }
        entry.Path = path;
        return entry;
    }

    public void Reconcile(IReadOnlyCollection<T> current, T? active)
    {
        var set = new HashSet<T>(current, ReferenceEqualityComparer.Instance);
        foreach (var stale in _opened.Keys.Where(x => !set.Contains(x)).ToArray()) Close(stale);
        foreach (var doc in current) Open(doc);
        if (active != null && set.Contains(active)) Activate(active);
        else if (_active != null) Leave(_active);
    }
}

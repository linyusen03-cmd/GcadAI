using GcadAI.Core;
using GcadAI.Protocol;

namespace GcadAI.Tests;

// Deliberately host-free data store. Tests exercise the production Batch/Broker, not the GCAD API.
internal sealed class MemoryDrawing : IDrawing
{
    public LayerInfo Layer { get; set; } = new("0", false, false, false, false, true, true);
    public StyleInfo Style { get; set; } = new("ISO-25", 1, 2.5, 1, "Standard", false, true);
    public Dictionary<string, EntityRow> Rows { get; private set; } = new(StringComparer.OrdinalIgnoreCase);
    public int Commits { get; private set; }
    public long Revision { get; set; }
    public int FailAfter { get; init; }
    public bool CorruptStage { get; init; }
    public bool CorruptPost { get; init; }
    public bool FailCommit { get; init; }
    public bool FailCleanup { get; init; }
    public bool FailAbort { get; init; }
    public int Aborts { get; private set; }
    public Action? AfterPerform { get; set; }
    public Action? AtCommit { get; set; }
    private int _next = 16;

    public Snapshot Read()
    {
        if (CorruptPost && Commits > 0) throw new IOException("injected read failure");
        return new([Layer], [Style], new(Rows, StringComparer.OrdinalIgnoreCase));
    }

    public IEdit Begin() => new Edit(this);

    private sealed class Edit(MemoryDrawing store) : IEdit
    {
        private readonly Snapshot _staged = store.Read();
        private int _executed;

        public Snapshot Inspect() => new(_staged.Layers, _staged.DimStyles,
            new(_staged.Entities, StringComparer.OrdinalIgnoreCase));

        public string Perform(Operation op)
        {
            string h = op.Handle ?? (store._next++).ToString("X");
            var row = op.Op == "dimAligned"
                ? new EntityRow(h, "dimAligned", op.Layer, A: op.A, B: op.B,
                    LinePoint: op.LinePoint, Scale: op.Scale ?? 1, Style: op.Style, Text: "",
                    Measurement: Math.Sqrt(Math.Pow(op.B![0] - op.A![0], 2) + Math.Pow(op.B[1] - op.A[1], 2)))
                : new EntityRow(h, "line", op.Layer, op.Start, op.End);
            _staged.Entities[h] = store.CorruptStage ? row with { Layer = "unexpected" } : row;
            store.AfterPerform?.Invoke();
            if (++_executed == store.FailAfter) throw new IOException("injected edit failure");
            return h;
        }

        public void Commit()
        {
            store.AtCommit?.Invoke();
            store.Rows = _staged.Entities;
            store.Commits++;
            store.Revision++;
            if (store.FailCommit) throw new IOException("injected failure during commit");
        }

        public void Abort()
        {
            store.Aborts++;
            if (store.FailAbort) throw new IOException("injected abort failure");
        }

        public void Dispose()
        {
            if (store.FailCleanup) throw new IOException("injected cleanup failure");
        }
    }
}

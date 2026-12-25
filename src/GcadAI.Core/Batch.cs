using GcadAI.Protocol;

namespace GcadAI.Core;

internal sealed record LayerInfo(string Name, bool Locked, bool Off, bool Frozen, bool Dependent,
    bool Plottable, bool Current);

internal sealed record StyleInfo(string Name, double Scale, double TextHeight, double LinearFactor,
    string TextStyle, bool Dependent, bool Current);

internal sealed record EntityRow(string Handle, string Type, string Layer,
    double[]? Start = null, double[]? End = null, double[]? A = null,
    double[]? B = null, double[]? LinePoint = null, string? Style = null, double? Scale = null,
    double? Measurement = null, string? Text = null);

internal sealed record Snapshot(LayerInfo[] Layers, StyleInfo[] DimStyles,
    Dictionary<string, EntityRow> Entities)
{
    public object Project(string[]? handles, long revision)
    {
        IEnumerable<EntityRow> rows = handles == null ? Entities.Values :
            handles.Where(Entities.ContainsKey).Select(h => Entities[h]);
        return new
        {
            revision,
            modelCount = Entities.Count,
            layers = Layers,
            dimStyles = DimStyles,
            entities = rows.ToArray(),
            missingHandles = handles?.Where(h => !Entities.ContainsKey(h)).ToArray() ?? []
        };
    }

    public void Validate(Operation[] operations)
    {
        foreach (var op in operations)
        {
            var layer = Layers.SingleOrDefault(x => x.Name == op.Layer);
            Rejection.Require(layer is { Locked: false, Frozen: false, Off: false, Dependent: false, Plottable: true },
                "BAD_LAYER", $"{op.Id} 所需图层不存在、不可写或不可打印。");
            if (op.Op == "dimAligned")
            {
                var style = DimStyles.SingleOrDefault(x => x.Name == op.Style);
                Rejection.Require(style is { Scale: > 0, LinearFactor: 1, TextHeight: > 0, Dependent: false },
                    "BAD_STYLE", $"{op.Id} 需要有效、非注释性、线性比例为 1 的图内标注样式。");
            }
            if (op.Op == "setLine")
            {
                Rejection.Require(Entities.TryGetValue(op.Handle!, out var row) && row.Type == "line"
                    && row.Layer == op.Layer && Near(row.Start, op.ExpectedStart) && Near(row.End, op.ExpectedEnd),
                    "STALE_OBJECT", $"{op.Id} 的目标已丢失或与预期类型、图层、端点不符。");
            }
        }
        Rejection.Require(Entities.Count + operations.Count(x => x.Op != "setLine") <= 128,
            "MODEL_LIMIT", "M1 测试图模型空间上限为 128 个图元。");
    }

    private static bool Near(double[]? a, double[]? b) =>
        a is { Length: 3 } && b is { Length: 3 } && a.Zip(b).All(p => Math.Abs(p.First - p.Second) <= 1e-7);

    private static bool MatchDimension(Operation op, EntityRow row)
    {
        if (row.Type != "dimAligned" || !Near(row.A, op.A) || !Near(row.B, op.B)
            || row.LinePoint == null || row.Style != op.Style || !string.IsNullOrEmpty(row.Text)
            || row.Measurement == null || row.Scale is not > 0
            || (op.Scale.HasValue && op.Scale != row.Scale)) return false;
        var dx = op.B![0] - op.A![0];
        var dy = op.B[1] - op.A[1];
        var length = double.Hypot(dx, dy);
        // CAD may slide DimLinePoint along the dimension line. Compare signed normal offsets.
        var offset = (dx * (op.LinePoint![1] - row.LinePoint[1])
            - dy * (op.LinePoint[0] - row.LinePoint[0])) / length;
        return Math.Abs(row.Measurement.Value - length) <= 1e-7 && Math.Abs(offset) <= 1e-7
            && Math.Abs(row.LinePoint[2]) <= 1e-7;
    }

    public void VerifyAgainst(Snapshot original, Operation[] operations, string[] handles)
    {
        var touched = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        Rejection.Require(Entities.Count == original.Entities.Count + operations.Count(op => op.Op != "setLine"),
            "COUNT_MISMATCH", "模型空间图元数量不符。");
        foreach (var (op, handle) in operations.Zip(handles))
        {
            bool correctHandle = op.Op == "setLine" ? string.Equals(handle, op.Handle, StringComparison.OrdinalIgnoreCase)
                : !original.Entities.ContainsKey(handle);
            Rejection.Require(correctHandle && touched.Add(handle) && Entities.TryGetValue(handle, out var row)
                && row.Layer == op.Layer && (op.Op == "dimAligned" ? MatchDimension(op, row) :
                    row.Type == "line" && Near(row.Start, op.Start) && Near(row.End, op.End)),
                "GEOMETRY_MISMATCH", $"操作 {op.Id} 的标识或几何不符。");
        }
        foreach (var (key, before) in original.Entities)
        {
            if (touched.Contains(key)) continue;
            Rejection.Require(Entities.TryGetValue(key, out var after) && Wire.Digest(before) == Wire.Digest(after),
                "UNEXPECTED_CHANGE", $"非目标图元 {key} 发生变化。");
        }
    }
}

internal interface IEdit : IDisposable
{
    Snapshot Inspect();
    string Perform(Operation operation);
    void Commit();
    void Abort();
}

internal sealed class TransactionCleanupException(Exception inner)
    : Exception("Unable to confirm transaction cleanup", inner);

internal interface IDrawing
{
    Snapshot Read();
    IEdit Begin();
}

internal static class Batch
{
    public static object Apply(IDrawing drawing, Job job, Action? confirmTarget = null,
        Action<Snapshot, Snapshot>? record = null)
    {
        var operations = job.Request.Operations!;
        var handles = new string[operations.Length];
        Snapshot original;
        var edit = drawing.Begin();
        bool commitStarted = false;
        try
        {
            original = edit.Inspect();
            original.Validate(operations);
            for (int i = 0; i < operations.Length; i++)
            {
                job.CheckCancellation();
                handles[i] = edit.Perform(operations[i]);
            }
            edit.Inspect().VerifyAgainst(original, operations, handles);
            confirmTarget?.Invoke();
            job.BeginCommit();
            commitStarted = true;
            edit.Commit();
            job.MarkCommitted();
        }
        catch when (!commitStarted)
        {
            try { edit.Abort(); }
            catch (Exception error) { throw new TransactionCleanupException(error); }
            throw;
        }
        finally
        {
            try { edit.Dispose(); }
            catch (Exception error) { throw new TransactionCleanupException(error); }
        }

        // The writer is disposed before opening a fresh read transaction.
        var actual = drawing.Read();
        actual.VerifyAgainst(original, operations, handles);
        record?.Invoke(original, actual);
        return new
        {
            verified = true,
            modelCount = actual.Entities.Count,
            added = operations.Count(x => x.Op != "setLine"),
            modified = operations.Count(x => x.Op == "setLine"),
            deleted = 0,
            warnings = Array.Empty<string>(),
            results = operations.Zip(handles, (op, h) => new
            {
                op.Id,
                op.Op,
                handle = h,
                status = "verified",
                entity = actual.Entities[h]
            }).ToArray()
        };
    }
}

using GcadAI.Protocol;

namespace GcadAI.Core;

// One manual load in an already running process. No path may be supplied by a pipe client.
internal sealed record InspectionScope(int ProcessId, long StartTimeUtcTicks, string DrawingName)
{
    public string Bind(int pid, long started, object? titled, string name, string database)
    {
        Rejection.Require(pid == ProcessId && started == StartTimeUtcTicks,
            "STALE_SESSION", "本次只读授权与当前浩辰进程不符。");
        Rejection.Require(Binding.MatchesNamedDrawing(titled, name, database, name)
            && string.Equals(Path.GetExtension(name), ".dwg", StringComparison.OrdinalIgnoreCase)
            && string.Equals(Path.GetFileName(name), DrawingName, StringComparison.OrdinalIgnoreCase),
            "WRONG_DOCUMENT", "当前文档与本次只读接入指定的 DWG 不符。");
        return name;
    }
}

using GcadAI.Protocol;

namespace GcadAI.Core;

// No host objects may cross into the pipe worker threads.
internal sealed record DrawingState(
    string SessionId, string DocumentId, string FullName, bool IsNamed, bool IsActive,
    bool IsReadOnly, bool IsModelSpace, int DocumentCount, int CmdActive, string Command,
    int UndoCtl, string Unit, long Revision);

internal static class Binding
{
    public static bool MatchesNamedDrawing(object? titled, string? document, string? database, string expected) =>
        (titled is true || (titled is short or int or long or byte or ushort && Convert.ToInt64(titled) == 1))
        && Path.IsPathFullyQualified(expected)
        && string.Equals(document, expected, StringComparison.OrdinalIgnoreCase)
        && string.Equals(database, expected, StringComparison.OrdinalIgnoreCase);

    public static void Check(Identity host, Request request, DrawingState state, string ownCommand = "")
    {
        var t = request.Target!;
        Rejection.Require(t.SessionId == host.SessionId && state.SessionId == host.SessionId
            && t.DocumentId == state.DocumentId && state.IsNamed && state.IsActive && state.DocumentCount == 1
            && string.Equals(host.SandboxPath, t.ExpectedPath, StringComparison.OrdinalIgnoreCase)
            && string.Equals(host.SandboxPath, state.FullName, StringComparison.OrdinalIgnoreCase),
            "WRONG_DOCUMENT", "仅允许当前进程中唯一的专用测试图，切图后须重新绑定。");
        Rejection.Require(state.IsModelSpace && t.Space == "model", "WRONG_SPACE", "M1 仅支持模型空间。");
        bool idle = state.CmdActive == 0 && string.IsNullOrEmpty(state.Command);
        bool executing = ownCommand.Length > 0 && state.CmdActive is 0 or 1
            && string.Equals(state.Command, ownCommand, StringComparison.OrdinalIgnoreCase);
        Rejection.Require(ownCommand.Length == 0 ? idle : executing, "CAD_BUSY", "CAD 忙碌或命令上下文不符。");
        if (request.Coordinates != null)
            Rejection.Require(state.Unit == request.Coordinates.Unit, "UNIT_MISMATCH", "单位未定义或与实际图纸不符。");
        if (request.Mutates || request.Action == "validate")
        {
            Rejection.Require(!state.IsReadOnly, "READ_ONLY", "测试图只读。");
            Rejection.Require((state.UndoCtl & 1) != 0 && (state.UndoCtl & 10) == 0,
                "UNDO_UNAVAILABLE", "撤销已关闭、仅限一步或已有活动撤销组。");
        }
    }
}

// A plan is valid for one matching apply only. A new validation supersedes the old one.
internal sealed class Plans(TimeProvider clock)
{
    private sealed record Ticket(string Id, string Digest, string RequestId, long Revision, long Created);
    private Ticket? _current;

    public string Issue(Request request, long revision)
    {
        _current = new Ticket(Guid.NewGuid().ToString("N"), request.PlanDigest(), request.RequestId,
            revision, clock.GetTimestamp());
        return _current.Id;
    }

    public void Check(Request request, long revision)
    {
        var ticket = _current;
        Rejection.Require(ticket is not null && ticket.Id == request.ValidationId
            && request.RequestId != ticket.RequestId && request.PlanDigest() == ticket.Digest
            && revision == ticket.Revision
            && clock.GetElapsedTime(ticket.Created) < TimeSpan.FromMinutes(2),
            "STALE_PLAN", "预检编号、图纸状态或批次不匹配，或预检已过期。");
    }

    public void Consume(Request request, long revision)
    {
        Check(request, revision);
        _current = null;
    }
}

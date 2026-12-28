using GcadAI.Protocol;

namespace GcadAI.Core;

// No host objects may cross into the pipe worker threads.
internal sealed record DrawingState(
    string SessionId, string DocumentId, string FullName, bool IsNamed, bool IsActive,
    bool IsReadOnly, bool IsModelSpace, int DocumentCount, int CmdActive, string Command,
    int UndoCtl, string Unit, long Revision, long ActivationId);

internal static class Binding
{
    public static string DrawingUnit(int databaseUnits, int activeUnits) => (databaseUnits, activeUnits) switch
    {
        (4, 4) => "mm",
        (6, 6) => "m",
        _ => "unknown"
    };

    public static void RequirePlotCopy(bool readOnly, int dbmod)
    {
        Rejection.Require(!readOnly, "READ_ONLY", "只读图不启动原生打印。");
        Rejection.Require(dbmod >= 0, "PREVIEW_ENVIRONMENT", "无法确认源图修改状态。");
    }

    public static bool MatchesNamedDrawing(object? titled, string? document, string? database, string expected) =>
        (titled is true || (titled is short or int or long or byte or ushort && Convert.ToInt64(titled) == 1))
        && Path.IsPathFullyQualified(expected)
        && string.Equals(document, expected, StringComparison.OrdinalIgnoreCase)
        && string.Equals(database, expected, StringComparison.OrdinalIgnoreCase);

    public static void Check(Identity host, Request request, DrawingState state, string ownCommand = "")
    {
        var t = request.Target!;
        Rejection.Require(t.SessionId == host.SessionId && state.SessionId == host.SessionId
            && t.DocumentId == state.DocumentId && state.IsNamed && state.IsActive && state.DocumentCount > 0
            && string.Equals(t.ExpectedPath, state.FullName, StringComparison.OrdinalIgnoreCase),
            "WRONG_DOCUMENT", "会话、活动文档或完整路径不符，拒绝转移请求。");
        Rejection.Require(state.ActivationId > 0 && t.ActivationId == state.ActivationId,
            "STALE_ACTIVATION", "图纸曾失活或改名，请重新读取目标。");
        if (!request.BoundRead)
            Rejection.Require(host.AllowsDrawing(state.FullName), "INSPECTION_ONLY", "该文档不在当前服务允许的范围内。");
        bool allowLayout = request.BoundRead || host.Controlled &&
            (request.PaperWrite || request.Action is "document" or "undo");
        Rejection.Require(state.IsModelSpace ? t.Space == "model" : allowLayout && t.Space == "layout",
            "WRONG_SPACE", "当前空间与目标空间不符。");
        bool idle = state.CmdActive == 0 && string.IsNullOrEmpty(state.Command);
        bool executing = ownCommand.Length > 0 && state.CmdActive is 0 or 1
            && string.Equals(state.Command, ownCommand, StringComparison.OrdinalIgnoreCase);
        Rejection.Require(ownCommand.Length == 0 ? idle : executing, "CAD_BUSY", "CAD 忙碌或命令上下文不符。");
        if (request.Coordinates != null)
            Rejection.Require(state.Unit == request.Coordinates.Unit, "UNIT_MISMATCH", "单位未定义或与实际图纸不符。");
        if (request.Mutates || request.Action == "validate")
        {
            Rejection.Require(state.Unit is "mm" or "m", "UNIT_MISMATCH", "单位未知或来源不一致，暂停写入和撤销。");
            Rejection.Require(!state.IsReadOnly, "READ_ONLY", "当前图纸只读。");
            Rejection.Require((state.UndoCtl & 1) != 0 && (state.UndoCtl & 10) == 0,
                "UNDO_UNAVAILABLE", "撤销已关闭、仅限一步或已有活动撤销组。");
        }
    }
}

// A plan is valid for one matching apply only. A new validation supersedes the old one.
internal sealed class Plans(TimeProvider clock)
{
    private sealed record Ticket(string Id, string Digest, string RequestId, long Revision, long Created, string? PreviewDigest);
    private Ticket? _current;

    public void Clear() => _current = null;

    public string Issue(Request request, long revision, string? previewDigest = null)
    {
        _current = new Ticket(Guid.NewGuid().ToString("N"), request.PlanDigest(), request.RequestId,
            revision, clock.GetTimestamp(), previewDigest);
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
        if (request.Approval is { } grant)
            Rejection.Require(ticket!.PreviewDigest != null && grant == new Approval("approve_once",
                request.Target!.ExpectedPath, request.Method!, ticket.Id, ticket.PreviewDigest),
                "APPROVAL_MISMATCH", "单次授权与冻结的影响范围不一致。");
    }

    public string? Consume(Request request, long revision)
    {
        Check(request, revision);
        var digest = _current!.PreviewDigest;
        _current = null;
        return digest;
    }
}

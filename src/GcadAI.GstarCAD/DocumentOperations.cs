#if GCADAI_CONTROLLED
using System.Text.Json;
using GcadAI.Core;
using GcadAI.Protocol;
using Gssoft.Gscad.ApplicationServices;
using Gssoft.Gscad.DatabaseServices;
using App = Gssoft.Gscad.ApplicationServices.Core.Application;

namespace GcadAI.GstarCAD;

internal sealed partial class CadDispatcher
{
    // A return belongs to one uninterrupted activation, never to a path or to a handle.
    private sealed record Visit(string Id, DrawingState Origin, int OriginMod,
        DrawingState Selected, int SelectedMod, bool Temporary);
    private Visit? _visit;

    // GstarCAD writes the active viewport record while leaving a document. Keep the
    // real registry revision, and distinguish these events from actual entity edits.
    private (long Revision, string[] Events) ObserveDeparture(Document source, DrawingState before, Action switchDocument)
    {
        var db = _watchedDatabase ?? throw new Rejection("NO_STATE", "缺少原图事件监视。");
        var events = new HashSet<string>(StringComparer.Ordinal);
        int viewportEvents = 0;
        bool suspect = false;
        void Observe(DBObject? obj, string kind)
        {
            events.Add(kind + ":" + (obj?.GetType().Name ?? "unknown"));
            if (kind == "modified" && obj is ViewportTableRecord) viewportEvents++;
            else suspect = true;
        }
        void Changed(object sender, ObjectEventArgs e) => Observe(e.DBObject, "modified");
        void Added(object sender, ObjectEventArgs e) => Observe(e.DBObject, "membership");
        void Erased(object sender, ObjectErasedEventArgs e) => Observe(e.DBObject, "erased");
        try
        {
            db.ObjectModified += Changed;
            db.ObjectAppended += Added;
            db.ObjectUnappended += Added;
            db.ObjectReappended += Added;
            db.ObjectErased += Erased;
            switchDocument();
        }
        finally
        {
            db.ObjectModified -= Changed;
            db.ObjectAppended -= Added;
            db.ObjectUnappended -= Added;
            db.ObjectReappended -= Added;
            db.ObjectErased -= Erased;
        }
        var entry = _documents.Open(source);
        long delta = entry.Revision - before.Revision;
        string[] observed = events.ToArray();
        log("document_departure", new { before.DocumentId, before.Revision, after = entry.Revision, viewportEvents, observed });
        Rejection.Require(!suspect && entry.Id == before.DocumentId && delta >= 0 && delta <= viewportEvents,
            "DEPARTURE_CHANGED", "切图时原图发生未确认的变化，请保留现场。" + string.Join(",", observed));
        return (entry.Revision, observed);
    }

    private static void RequireDocumentIdle(Document doc)
    {
        Rejection.Require(App.DocumentManager.IsApplicationContext && App.IsQuiescent && doc.Editor.IsQuiescent
            && Sys("CMDACTIVE") == 0 && App.GetSystemVariable("CMDNAMES") is ""
            && string.IsNullOrEmpty(doc.CommandInProgress)
            && doc.Database.TransactionManager.NumberOfActiveTransactions == 0,
            "CAD_BUSY", "切换图纸需要空闲的宿主和编辑器，且不能有外层事务。");
    }

    private static void RequireLocalDrawing(string path)
    {
        PlainFilePath(path, true);
        Rejection.Require(new DriveInfo(path[..3]).DriveType == DriveType.Fixed,
            "BAD_DRAWING", "只读打开仅允许本地固定磁盘的 DWG。");
        using var input = File.Open(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
        Span<byte> header = stackalloc byte[6];
        Rejection.Require(input.Length > header.Length && input.Read(header) == header.Length
            && header.StartsWith("AC10"u8) && char.IsAsciiDigit((char)header[4]) && char.IsAsciiDigit((char)header[5]),
            "BAD_DRAWING", "文件不含有效的 DWG 版本标记。");
    }

    private object DocumentOperation(Document doc, DrawingState state, Job job)
    {
        var request = job.Request;
        var docs = App.DocumentManager;
        Rejection.Require(job.Host.Controlled && !broker.InspectionOnly && _fixtures == null && _justOne == null
            && job.Host.AllowsDrawing(state.FullName), "SCOPE_DENIED", "跨图操作仅对受控版开放。");
        Rejection.Require(!_eventFailure && !broker.Blocked && broker.PendingWriteId == null && !_slot.IsStalled,
            "WRITE_BLOCKED", "文档事件异常或上次写入未核清。");
        RequireVersion(doc, state, request);
        RequireDocumentIdle(doc);

        var args = request.Args!.Value;
        bool opening = request.Method == "open_read_only";
        bool restoring = request.Method == "restore_document";
        string[] fields = ["document_id", "if_revision", "space", "if_dbmod", "path"];
        if (!opening) fields = [..fields, "target_document_id"];
        if (restoring) fields = [..fields, "switch_id", "close_temporary"];
        Rejection.Require((opening || restoring || request.Method == "activate_document")
            && args.EnumerateObject().Count() == fields.Length && fields.All(k => args.TryGetProperty(k, out _))
            && args.GetProperty("path").ValueKind == JsonValueKind.String
            && args.GetProperty("if_dbmod").ValueKind == JsonValueKind.Number
            && (opening || args.GetProperty("target_document_id").ValueKind == JsonValueKind.String)
            && (!restoring || (args.GetProperty("switch_id").ValueKind == JsonValueKind.String
                && args.GetProperty("close_temporary").ValueKind is JsonValueKind.True or JsonValueKind.False)),
            "BAD_REQUEST", "切图参数不完整或含无关字段。");
        int mod = Sys("DBMOD");
        Rejection.Require(mod >= 0 && args.GetProperty("if_dbmod").TryGetInt32(out int expected) && mod == expected,
            "STALE_READ", "活动图修改标记已变化。");
        string path = args.GetProperty("path").GetString()!;
        var paths = StringComparer.OrdinalIgnoreCase;
        Rejection.Require(path.Length is > 0 and <= 512 && job.Host.AllowsDrawing(path)
            && !paths.Equals(path, state.FullName) && paths.Equals(path, Path.GetFullPath(path)),
            "BAD_TARGET", "需要另一张图纸的完整规范 DWG 路径。");
        var before = new List<Document>();
        foreach (Document item in docs) before.Add(item);
        var candidates = before.Where(d => paths.Equals(path, d.Name) || paths.Equals(path, d.Database.Filename)).ToArray();
        Document? selected = null;
        string? id = null;
        if (opening)
        {
            Rejection.Require(candidates.Length == 0, "ALREADY_OPEN", "图纸已经打开，请按本次文档编号选择。");
            RequireLocalDrawing(path);
        }
        else
        {
            id = args.GetProperty("target_document_id").GetString();
            Rejection.Require(candidates.Length == 1 && paths.Equals(path, candidates[0].Name)
                && paths.Equals(path, candidates[0].Database.Filename) && _documents.Open(candidates[0]).Id == id,
                "WRONG_DOCUMENT", "未能按双路径和文档编号唯一定位已打开图纸。");
            selected = candidates[0];
        }

        var visit = _visit;
        bool close = restoring && args.GetProperty("close_temporary").GetBoolean();
        if (restoring)
        {
            Rejection.Require(visit != null && visit.Id == args.GetProperty("switch_id").GetString()
                && visit.Origin.DocumentId == id && paths.Equals(visit.Origin.FullName, path)
                && visit.Selected.DocumentId == state.DocumentId && visit.Selected.ActivationId == state.ActivationId
                && paths.Equals(visit.Selected.FullName, state.FullName)
                && _documents.Open(selected!).Revision == visit.Origin.Revision,
                "STALE_VISIT", "文档已重开、另行切换或不属于本次比对。保留当前活动图。");
            Rejection.Require(visit!.Selected.Revision == state.Revision && visit.SelectedMod == mod
                && state.IsReadOnly == visit.Selected.IsReadOnly && state.IsModelSpace == visit.Selected.IsModelSpace,
                "STALE_READ", "比对图状态已改变，停止自动恢复。");
            Rejection.Require(!close || (visit.Temporary && state.IsReadOnly && mod == 0),
                "CLOSE_DENIED", "只能关闭本次新开、只读且修改标记为零的临时图。");
        }

        RequireDocumentIdle(doc);
        Rejection.Require(Check(job).State == state && Sys("DBMOD") == mod && !_eventFailure,
            "STALE_DOCUMENT", "切换前的活动图核对失败。");
        job.BeginDocument();
        _visit = null;
        long originRevision = state.Revision;
        string[] departureEvents = [];
        if (!restoring)
        {
            (originRevision, departureEvents) = ObserveDeparture(doc, state, () =>
            {
                if (!opening) docs.MdiActiveDocument = selected!;
                else
                {
                    selected = DocumentCollectionExtension.Open(docs, path, true);
                    Rejection.Require(selected != null && !before.Any(d => ReferenceEquals(d, selected)),
                        "OPEN_UNVERIFIED", "无法确认本次新开图纸，保留现场。");
                }
            });
        }
        else if (close)
        {
            // Only the current, unchanged, newly opened read-only document can be discarded.
            // Never force a second activation if the host moves to an unexpected document.
            doc.CloseAndDiscard();
        }
        else docs.MdiActiveDocument = selected!;

        var after = new List<Document>();
        foreach (Document item in docs) after.Add(item);
        var active = docs.MdiActiveDocument;
        _documents.Reconcile(after, active);
        Rejection.Require(ReferenceEquals(active, selected) && selected!.IsActive && IsTarget(selected, path)
            && after.Count == before.Count + (opening ? 1 : close ? -1 : 0)
            && after.Count(d => ReferenceEquals(d, selected)) == 1
            && before.All(d => after.Any(a => ReferenceEquals(a, d)) == !(close && ReferenceEquals(doc, d))),
            "SWITCH_UNVERIFIED", "活动图或文档清单与预期不符。请重新核对现场，禁止重放。");
        var next = State(selected!);
        int nextMod = Sys("DBMOD");
        Rejection.Require(!_eventFailure && next.IsNamed && next.IsActive && next.ActivationId > state.ActivationId
            && next.DocumentId != state.DocumentId && (opening ? next.IsReadOnly : next.DocumentId == id)
            && next.CmdActive == 0 && next.Command.Length == 0 && nextMod >= 0,
            "SWITCH_UNVERIFIED", "无法确认新激活状态或只读标记，保留现场。");
        if (restoring)
            Rejection.Require(nextMod == visit!.OriginMod && next.IsReadOnly == visit.Origin.IsReadOnly
                && next.IsModelSpace == visit.Origin.IsModelSpace && next.Revision == visit.Origin.Revision,
                "RESTORE_UNVERIFIED", "原图身份已核对，但修改标记、空间或版本已变化。");
        else
            _visit = new Visit(request.RequestId, state with { Revision = originRevision }, mod, next, nextMod, opening);
        return new
        {
            request.Method, switchId = restoring ? visit!.Id : request.RequestId,
            openedReadOnly = opening, closedTemporary = close, origin = request.Target,
            target = new Target(next.SessionId, next.DocumentId, next.FullName,
                next.IsModelSpace ? "model" : "layout", next.ActivationId),
            dbmod = nextMod, next.Revision, originRevision, departureEvents
        };
    }
}
#endif

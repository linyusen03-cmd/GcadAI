using System.Security.Cryptography;
using GcadAI.Core;
using GcadAI.Protocol;
using Gssoft.Gscad.ApplicationServices;
using Gssoft.Gscad.DatabaseServices;
using Gssoft.Gscad.EditorInput;
using Gssoft.Gscad.Geometry;
using App = Gssoft.Gscad.ApplicationServices.Core.Application;

namespace GcadAI.GstarCAD;

/// <summary>Only these callbacks, all on the host thread, touch the active drawing.</summary>
internal sealed class CadDispatcher(Broker broker, string root, Action<string, object> log, string? inspectionPath = null)
{
    public const string ApplyCommand = "GCADAIM1APPLY";
    public const string UndoCommand = "GCADAIM1UNDO";
    public const string InputCommand = "GCADAIM1INPUT";
    public const string PreviewCommand = "GCADAIM1PREVIEW";
    private const string TemplateHash = "7B84A7298D7798465015FD8AEDC5214A056B885D93C7FA2F748FBDAA5706FF54";
    private readonly int _thread = Environment.CurrentManagedThreadId;
    private readonly Plans _plans = new(TimeProvider.System);
    private readonly UndoGuard _undo = new();
    private Document? _watched;
    private string _documentId = "";
    private long _revision;
    private bool _inside;
    private readonly CommandSlot _slot = new();

    public void Attach()
    {
        if (broker.InspectionOnly)
        {
            var doc = App.DocumentManager.MdiActiveDocument;
            Rejection.Require(doc != null && inspectionPath != null && IsTarget(doc, inspectionPath),
                "WRONG_DOCUMENT", "只读绑定期间活动图纸发生变化。");
            _watched = doc;
            _documentId = Guid.NewGuid().ToString("N");
        }
        App.DocumentManager.DocumentToBeDeactivated += Invalidate;
        App.DocumentManager.DocumentToBeDestroyed += Invalidate;
        App.Idle += OnIdle;
    }

    public void Detach()
    {
        App.Idle -= OnIdle;
        App.DocumentManager.DocumentToBeDeactivated -= Invalidate;
        App.DocumentManager.DocumentToBeDestroyed -= Invalidate;
        Unwatch();
    }

    private void Invalidate(object sender, DocumentCollectionEventArgs e)
    {
        if (!ReferenceEquals(e.Document, _watched)) return;
        _slot.Invalidate();
        try { Unwatch(); }
        catch (Exception error) { LogError(error); }
    }

    private void Unwatch()
    {
        _undo.Clear();
        var old = _watched;
        _watched = null;
        _documentId = "";
        if (old == null || broker.InspectionOnly) return;
        old.CommandWillStart -= CommandStarting;
        var db = old.Database;
        db.ObjectAppended -= Changed;
        db.ObjectModified -= Changed;
        db.ObjectErased -= Erased;
        db.ObjectReappended -= Changed;
        db.ObjectUnappended -= Changed;
    }

    // Conservative invalidation counter only. No event payload is represented as a committed delta.
    private void Changed(object sender, ObjectEventArgs e) => _revision++;
    private void Erased(object sender, ObjectErasedEventArgs e) => _revision++;

    private void CommandStarting(object sender, CommandEventArgs e)
    {
        try
        {
            if (_slot.IsQueued(UndoCommand)
                && string.Equals(e.GlobalCommandName, UndoCommand, StringComparison.OrdinalIgnoreCase)) return;
            _undo.Clear();
        }
        catch (Exception error) { _undo.Clear(); LogError(error); }
    }

    private void Watch(Document doc)
    {
        if (ReferenceEquals(_watched, doc)) return;
        Unwatch();
        var db = doc.Database;
        _watched = doc;
        doc.CommandWillStart += CommandStarting;
        db.ObjectAppended += Changed;
        db.ObjectModified += Changed;
        db.ObjectErased += Erased;
        db.ObjectReappended += Changed;
        db.ObjectUnappended += Changed;
        _documentId = Guid.NewGuid().ToString("N");
        _revision = 0;
    }

    private static int Sys(string name)
    {
        object value = App.GetSystemVariable(name);
        if (value is not (short or int or long or byte or ushort))
            throw new Rejection("NO_STATE", $"系统变量 {name} 不可用。");
        return Convert.ToInt32(value);
    }

    // GstarCAD 26.2.0.1226 exposes Document.IsNamedDrawing but throws NotImplementedException.
    // Check the active drawing's native variable and two independent full paths instead.
    private static bool IsTarget(Document doc, string path) =>
        Binding.MatchesNamedDrawing(App.GetSystemVariable("DWGTITLED"), doc.Name, doc.Database.Filename, path);

    private DrawingState State(Document doc)
    {
        var db = doc.Database;
        return new DrawingState(broker.Host.SessionId, _documentId, doc.Name, IsTarget(doc, broker.Host.SandboxPath),
            doc.IsActive && ReferenceEquals(_watched, doc) && ReferenceEquals(App.DocumentManager.MdiActiveDocument, doc),
            doc.IsReadOnly, db.TileMode && db.CurrentSpaceId == SymbolUtilityServices.GetBlockModelSpaceId(db),
            App.DocumentManager.Count, Sys("CMDACTIVE"), doc.CommandInProgress ?? "", Sys("UNDOCTL"),
            db.Insunits switch { UnitsValue.Millimeters => "mm", UnitsValue.Meters => "m", _ => "unknown" },
            _revision);
    }

    private object InspectStatus(bool includeLayers)
    {
        var docs = App.DocumentManager;
        var doc = docs.MdiActiveDocument ?? throw new Rejection("NO_DOCUMENT", "没有活动文档。");
        void CheckDocument() => Rejection.Require(ReferenceEquals(_watched, doc)
            && ReferenceEquals(docs.MdiActiveDocument, doc) && doc.IsActive
            && inspectionPath != null && IsTarget(doc, inspectionPath),
            "WRONG_DOCUMENT", "原只读接入已失效，禁止自动切换目标。");
        CheckDocument();
        int cmdActive = Sys("CMDACTIVE");
        int dbmod = Sys("DBMOD");
        string command = doc.CommandInProgress ?? "";
        object? summary = null;
        if (includeLayers)
        {
            Rejection.Require(cmdActive == 0 && command.Length == 0 && App.IsQuiescent
                && doc.Editor.IsQuiescent && App.GetSystemVariable("CMDNAMES") is string { Length: 0 },
                "CAD_BUSY", "请等待 CAD 空闲后再读取图层。");
            summary = Drawing.LayerSummary(doc.Database);
            CheckDocument();
            Rejection.Require(Sys("DBMOD") == dbmod && Sys("CMDACTIVE") == 0,
                "STALE_DOCUMENT", "读取期间图纸状态发生变化，请重新核对。");
        }
        int insunits = Sys("INSUNITS");
        return new
        {
            inspectionOnly = true,
            documents = new[] { new { path = doc.Name, active = true, readOnly = doc.IsReadOnly } },
            activeDatabasePath = doc.Database.Filename,
            active = new
            {
                target = new Target(broker.Host.SessionId, _documentId, doc.Name, doc.Database.TileMode ? "model" : "layout"),
                isActive = true,
                documentCount = docs.Count,
                isReadOnly = doc.IsReadOnly,
                cmdActive,
                command,
                dbmod,
                insunits,
                unit = insunits switch { 4 => "mm", 6 => "m", _ => "unknown" },
                layout = App.GetSystemVariable("CTAB")
            },
            summary,
            hostVersion = "26.2.0.1226",
            pluginVersion = Plugin.Extension.Version
        };
    }

    private object Status()
    {
        var docs = App.DocumentManager;
        var doc = docs.MdiActiveDocument;
        var documents = new List<object>();
        foreach (Document item in docs)
            documents.Add(new { path = item.Name, active = ReferenceEquals(item, doc), readOnly = item.IsReadOnly });
        object? active = null;
        if (doc != null && IsTarget(doc, broker.Host.SandboxPath))
        {
            Watch(doc);
            var state = State(doc);
            active = new
            {
                target = new Target(state.SessionId, state.DocumentId, state.FullName,
                    state.IsModelSpace ? "model" : "layout"),
                state.Revision,
                state.IsReadOnly,
                state.CmdActive,
                state.Command,
                state.UndoCtl,
                state.Unit,
                state.DocumentCount,
                state.IsActive,
                dbmod = Sys("DBMOD"),
                insunits = Sys("INSUNITS"),
                layout = App.GetSystemVariable("CTAB"),
                ucs = doc.Editor.CurrentUserCoordinateSystem.ToArray(),
                quiescent = App.IsQuiescent,
                editorQuiescent = doc.Editor.IsQuiescent,
                undoRecording = doc.Database.UndoRecording,
                cmdNames = App.GetSystemVariable("CMDNAMES"),
                backgroundPlot = App.GetSystemVariable("BACKGROUNDPLOT")
            };
        }
        return new
        {
            documents,
            active,
            activeDatabasePath = doc?.Database.Filename,
            dwgTitled = doc == null ? null : App.GetSystemVariable("DWGTITLED"),
            broker.Host.SandboxPath,
            broker.Blocked,
            broker.PendingWriteId,
            undoableRequestId = _undo.Candidate(_revision),
            dispatchStalled = _slot.IsStalled,
            hostVersion = "26.2.0.1226",
            pluginVersion = Plugin.Extension.Version
        };
    }

    private static void CheckFixture(string path)
    {
        var file = new FileInfo(path);
        Rejection.Require(file.Exists && file.Length == 41161 && !file.Attributes.HasFlag(FileAttributes.ReparsePoint)
            && !file.Directory!.Attributes.HasFlag(FileAttributes.ReparsePoint), "WRONG_FIXTURE",
            "测试图缺失或不再是原始公制模板副本。");
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        Rejection.Require(Convert.ToHexString(SHA256.HashData(stream)) == TemplateHash,
            "WRONG_FIXTURE", "测试图磁盘内容与初始副本不同。");
    }

    private (Document Document, DrawingState State) Check(Job job, string command = "")
    {
        Rejection.Require(Environment.CurrentManagedThreadId == _thread, "WRONG_THREAD", "拒绝在非宿主线程运行。");
        var doc = App.DocumentManager.MdiActiveDocument
            ?? throw new Rejection("NO_DOCUMENT", "没有活动图。");
        Rejection.Require(ReferenceEquals(_watched, doc), "WRONG_DOCUMENT", "活动图已变化，请重新绑定。");
        var state = State(doc);
        if (command.Length > 0)
            log("context", new
            {
                job.Request.RequestId,
                expectedCommand = command,
                activeCommand = state.Command,
                state.CmdActive,
                state.UndoCtl,
                state.Revision,
                appContext = App.DocumentManager.IsApplicationContext,
                lockMode = doc.LockMode(true).ToString(),
                recording = doc.Database.UndoRecording
            });
        Binding.Check(job.Host, job.Request, state, command);
        if (job.Request.Mutates || job.Request.Action == "validate")
            Rejection.Require(doc.Database.UndoRecording, "UNDO_UNAVAILABLE", "数据库未记录撤销。");
        if (command is ApplyCommand or UndoCommand)
            Rejection.Require(!App.DocumentManager.IsApplicationContext && doc.LockMode(true) is
                DocumentLockMode.Write or DocumentLockMode.ExclusiveWrite or DocumentLockMode.AutoWrite
                or DocumentLockMode.ProtectedAutoWrite, "NO_LOCK", "当前命令无已确认的文档写锁。");
        if (job.Request.Action is not ("query" or "verify")) CheckFixture(state.FullName);
        return (doc, state);
    }

    private void OnIdle(object? sender, EventArgs e)
    {
        if (_inside) return;
        _undo.OnIdle(_revision);
        if (broker.Pending is not { } job) return;
        if (_slot.IsWaiting(job)) return;
        _inside = true;
        try
        {
            if (Environment.CurrentManagedThreadId != _thread)
                throw new Rejection("WRONG_THREAD", "Idle 与 NETLOAD 不在同一线程。");
            if (broker.InspectionOnly)
            {
                job.Run(j => InspectStatus(j.Request.Action == "status"), LogError);
                return;
            }
            string? command = job.Request.Action switch
            {
                "apply" => ApplyCommand,
                "undo" => UndoCommand,
                "prompt" => InputCommand,
                "preview" => PreviewCommand,
                _ => null
            };
            if (command == null)
            {
                job.Run(Read, LogError);
                return;
            }
            var (doc, state) = Check(job);
            Rejection.Require(App.IsQuiescent && doc.Editor.IsQuiescent
                && App.GetSystemVariable("CMDNAMES") is string { Length: 0 }, "CAD_BUSY", "未能确认宿主与编辑器均空闲。");
            if (job.Request.Action == "apply")
                _plans.Check(job.Request, state.Revision);
            if (job.Request.Action == "undo")
                _undo.Check(job.Request, state.Revision);
            // Only fixed command names. Never include input data in a command string.
            _slot.Schedule(job, command, name => doc.SendStringToExecute(name + " ", false, false, false));
        }
        catch (Exception error)
        {
            if (job.Completion.IsCompleted) LogError(error);
            else job.Run(_ => throw error, LogError);
        }
        finally { _inside = false; }
    }

    private object Read(Job job)
    {
        if (job.Request.Action is "status" or "discover" or "documents") return Status();
        var (doc, state) = Check(job);
        if (job.Request.Action == "validate")
        {
            int count = Drawing.Validate(doc.Database, job.Request);
            return new
            {
                validationId = _plans.Issue(job.Request, _revision),
                revision = _revision,
                modelCount = count,
                operationCount = job.Request.Operations!.Length
            };
        }
        if (job.Request.Action is "query" or "verify")
            return Drawing.Query(doc.Database, job.Request.Handles, state.Revision);
        throw new Rejection("UNSUPPORTED", "未知读取操作。");
    }

    public void ExecuteScheduled(string name)
    {
        if (_slot.Take(name) is not { } job) return;
        _inside = true;
        try
        {
            job.Run(j =>
            {
                var (doc, state) = Check(j, name);
                if (name == ApplyCommand)
                {
                    _plans.Consume(j.Request, state.Revision);
                    _undo.Clear();
                    return Drawing.Apply(doc, j, () => Check(j, name), (before, after) => _undo.Record(j, before, after));
                }
                if (name == UndoCommand)
                {
                    Rejection.Require(doc.Database.TransactionManager.NumberOfActiveTransactions == 0,
                        "OUTER_TRANSACTION", "禁止在活动事务内执行 U。");
                    var drawing = new Drawing(doc.Database);
                    return _undo.Execute(j, () => _revision, drawing.Read, () => Check(j, name), () =>
                    {
                        doc.Editor.Command("_.U");
                        Rejection.Require(ReferenceEquals(_watched, doc)
                            && ReferenceEquals(App.DocumentManager.MdiActiveDocument, doc),
                            "WRONG_DOCUMENT", "撤销期间文档发生变化。");
                    });
                }
                return name switch
                {
                    InputCommand => Prompt(doc, j),
                    PreviewCommand => PlotPreview.Export(doc, j, root),
                    _ => throw new Rejection("UNSUPPORTED", "无效的内部命令。")
                };
            }, LogError);
        }
        finally { _inside = false; }
    }

    private object Prompt(Document doc, Job job)
    {
        Rejection.Require(doc.Editor.CurrentUserCoordinateSystem.IsEqualTo(Matrix3d.Identity),
            "UNSUPPORTED_UCS", "M1 点选仅允许与 WCS 重合的 UCS。");
        int count = job.Request.Kind == "point" ? 1 : 2;
        var points = new List<double[]>();
        for (int i = 0; i < count; i++)
        {
            job.CheckCancellation();
            var answer = doc.Editor.GetPoint(i == 0 ? "\nGcadAI 指定插入点或第一柱脚，Esc 取消 " : "\nGcadAI 指定第二柱脚，Esc 取消 ");
            if (answer.Status != PromptStatus.OK) throw new Rejection("CANCELLED", "点选已取消或无效。");
            Check(job, InputCommand);
            points.Add(answer.Value.ToArray());
        }
        return new { frame = "WCS", points };
    }

    private void LogError(Exception e) => log("cad_error", new
    {
        type = e.GetType().Name,
        e.Message,
        e.StackTrace,
        cause = e.GetBaseException().GetType().Name,
        causeMessage = e.GetBaseException().Message
    });
}

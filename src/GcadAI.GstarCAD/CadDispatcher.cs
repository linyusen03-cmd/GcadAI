using GcadAI.Core;
using GcadAI.Protocol;
using GcadAI.Tracking;
using GcadAI.Input;
using Gssoft.Gscad.ApplicationServices;
using Gssoft.Gscad.DatabaseServices;
using Gssoft.Gscad.EditorInput;
using Gssoft.Gscad.Geometry;
using App = Gssoft.Gscad.ApplicationServices.Core.Application;

namespace GcadAI.GstarCAD;

/// <summary>Only host-thread callbacks touch the application, documents and databases.</summary>
internal sealed partial class CadDispatcher
{
    public const string ApplyCommand = "GCADAIM2APPLY";
    public const string UndoCommand = "GCADAIM2UNDO";
    public const string InputCommand = "GCADAIM2INPUT";
    public const string PreviewCommand = "GCADAIM2PREVIEW";
    private readonly int _thread = Environment.CurrentManagedThreadId;
    private readonly Plans _plans = new(TimeProvider.System);
    private readonly UndoGuard _undo = new();
    private readonly CommandSlot _slot = new();
    private readonly DocumentRegistry<Document> _documents;
    private readonly Dictionary<Document, CadChanges> _subscriptions = new(ReferenceEqualityComparer.Instance);
    private readonly Broker broker;
    private readonly string root;
    private readonly Action<string, object> log;
    private readonly FixtureScope? _fixtures;
    private readonly string? _justOne;
    private Document? _bound;
    private Document? _watched;
    private Database? _watchedDatabase;
    private ObjectEventHandler? _changeHandler;
    private ObjectErasedEventHandler? _eraseHandler;
    private DocumentRegistry<Document>.Entry? _watchState;
    private bool _inside;
    private bool _eventFailure;
    private long Revision => _watchState?.Revision ?? 0;

    public CadDispatcher(Broker broker, string root, Action<string, object> log, FixtureScope? fixtures, string? scope)
    {
        this.broker = broker;
        this.root = root;
        this.log = log;
        _fixtures = fixtures;
        _justOne = scope;
        _documents = new DocumentRegistry<Document>(Invalidate);
    }

    public void Attach()
    {
        var docs = App.DocumentManager;
        if (_justOne != null)
        {
            _bound = docs.MdiActiveDocument;
            Rejection.Require(_bound != null && IsTarget(_bound, _justOne), "WRONG_DOCUMENT", "单图绑定失败。");
            _documents.Observe(_bound!, _justOne);
        }
        if (_fixtures != null)
        {
            var doc = docs.MdiActiveDocument;
            Rejection.Require(doc != null && docs.Count == 1 && IsTarget(doc, _fixtures.First),
                "WRONG_FIXTURE", "测试会话必须由唯一指定的 A 图启动。");
        }
        docs.DocumentCreated += OnCreated;
        docs.DocumentToBeDeactivated += OnLeaving;
        docs.DocumentActivated += OnActivated;
        docs.DocumentBecameCurrent += OnActivated;
        docs.DocumentToBeDestroyed += OnClosing;
        App.Idle += OnIdle;
    }

    public void Detach()
    {
        App.Idle -= OnIdle;
        var docs = App.DocumentManager;
        docs.DocumentCreated -= OnCreated;
        docs.DocumentToBeDeactivated -= OnLeaving;
        docs.DocumentActivated -= OnActivated;
        docs.DocumentBecameCurrent -= OnActivated;
        docs.DocumentToBeDestroyed -= OnClosing;
        Invalidate();
        foreach (var doc in _subscriptions.Keys.ToArray()) EndSubscription(doc);
    }

    private void EndSubscription(Document doc)
    {
        if (!_subscriptions.Remove(doc, out var tracker)) return;
        try { tracker.Dispose(); }
        catch (Exception e) { _eventFailure = true; LogError(e); }
    }

    private void Transition(DocumentCollectionEventArgs args, Action<Document> change)
    {
        try
        {
            if (args.Document == null)
            {
                foreach (var doc in _subscriptions.Keys.ToArray()) EndSubscription(doc);
                _documents.Reconcile([], null);
                Invalidate();
                return;
            }
            change(args.Document);
        }
        catch (Exception e)
        {
            // Never let event errors escape the plugin or allow uncertain state to authorize a write.
            _eventFailure = true;
            Invalidate();
            LogError(e);
        }
    }

    private void OnCreated(object sender, DocumentCollectionEventArgs e) =>
        Transition(e, d => _documents.Open(d));
    private void OnActivated(object sender, DocumentCollectionEventArgs e) =>
        Transition(e, _documents.Activate);
    private void OnLeaving(object sender, DocumentCollectionEventArgs e) =>
        Transition(e, _documents.Leave);
    private void OnClosing(object sender, DocumentCollectionEventArgs e) =>
        Transition(e, doc =>
        {
            _slot.Closed(_documents.Open(doc).Id);
            EndSubscription(doc);
            _documents.Close(doc);
        });

    private void Invalidate()
    {
        _bound = null;
        _slot.Invalidate();
        _plans.Clear();
        _undo.Clear();
        _proof = null;
        var prior = _watched;
        var previousDb = _watchedDatabase;
        var changed = _changeHandler;
        var erased = _eraseHandler;
        _changeHandler = null;
        _eraseHandler = null;
        _watched = null;
        _watchedDatabase = null;
        _watchState = null;
        if (prior == null || previousDb == null) return;
        void Remove(Action detach)
        {
            try { detach(); }
            catch (Exception e) { _eventFailure = true; LogError(e); }
        }
        Remove(() => prior.CommandWillStart -= CommandStarting);
        Remove(() => previousDb.ObjectAppended -= changed);
        Remove(() => previousDb.ObjectModified -= changed);
        Remove(() => previousDb.ObjectErased -= erased);
        Remove(() => previousDb.ObjectReappended -= changed);
        Remove(() => previousDb.ObjectUnappended -= changed);
    }

    private void CommandStarting(object sender, CommandEventArgs e)
    {
        try
        {
            if (_slot.IsQueued(UndoCommand)
                && string.Equals(e.GlobalCommandName, UndoCommand, StringComparison.OrdinalIgnoreCase)) return;
            _undo.Clear();
            _proof = null;
        }
        catch (Exception error) { _undo.Clear(); LogError(error); }
    }

    private void Watch(Document doc, DocumentRegistry<Document>.Entry entry)
    {
        if (ReferenceEquals(_watched, doc)) return;
        var db = doc.Database;
        _watched = doc;
        _watchedDatabase = db;
        _watchState = entry;
        // The 2026 event sender does not reliably share the managed Database wrapper.
        // Bind each registration to its own activation, including A -> B -> A transitions.
        long generation = entry.Activation;
        void Changed()
        {
            if (generation == entry.Activation && ReferenceEquals(entry, _watchState))
                entry.Revision++;
        }
        _changeHandler = (_, _) => Changed();
        _eraseHandler = (_, _) => Changed();
        try
        {
            doc.CommandWillStart += CommandStarting;
            db.ObjectAppended += _changeHandler;
            db.ObjectModified += _changeHandler;
            db.ObjectErased += _eraseHandler;
            db.ObjectReappended += _changeHandler;
            db.ObjectUnappended += _changeHandler;
        }
        catch
        {
            _eventFailure = true;
            Invalidate();
            throw;
        }
    }

    private static int Sys(string name)
    {
        object value = App.GetSystemVariable(name);
        if (value is not (short or int or long or byte or ushort))
            throw new Rejection("NO_STATE", $"系统变量 {name} 不可用。");
        return Convert.ToInt32(value);
    }

    // Document.IsNamedDrawing throws in 26.2.0.1226.
    private static bool IsTarget(Document doc, string path) =>
        Binding.MatchesNamedDrawing(App.GetSystemVariable("DWGTITLED"), doc.Name, doc.Database.Filename, path);

    private DrawingState State(Document doc)
    {
        var entry = _documents.Observe(doc, doc.Name);
        var db = doc.Database;
        string unit = Binding.DrawingUnit((int)db.Insunits, Sys("INSUNITS"));
        _undo.ObserveUnit(unit);
        return new DrawingState(broker.Host.SessionId, entry.Id, doc.Name, IsTarget(doc, doc.Name),
            doc.IsActive && _documents.IsActive(doc) && ReferenceEquals(App.DocumentManager.MdiActiveDocument, doc),
            doc.IsReadOnly, db.TileMode && db.CurrentSpaceId == SymbolUtilityServices.GetBlockModelSpaceId(db),
            App.DocumentManager.Count, Sys("CMDACTIVE"), doc.CommandInProgress ?? "", Sys("UNDOCTL"),
            unit, entry.Revision, entry.Activation);
    }

    private object Status(bool withLayers)
    {
        var docs = App.DocumentManager;
        var doc = docs.MdiActiveDocument;
        var all = new List<Document>();
        foreach (Document item in docs) all.Add(item);
        _documents.Reconcile(all, doc);
        foreach (var old in _subscriptions.Keys.Where(d => !all.Any(v => ReferenceEquals(v, d))).ToArray())
            EndSubscription(old);
        if (_justOne != null)
        {
            Rejection.Require(doc != null && ReferenceEquals(_bound, doc) && IsTarget(doc, _justOne),
                "WRONG_DOCUMENT", "单图只读授权已失效。");
            all.RemoveAll(item => !ReferenceEquals(item, doc));
        }
        var documents = all.Select(item => new
        {
            path = item.Name,
            documentId = _documents.Open(item).Id,
            active = ReferenceEquals(item, doc),
            named = Path.IsPathFullyQualified(item.Name) && string.Equals(item.Name, item.Database.Filename, StringComparison.OrdinalIgnoreCase),
            readOnly = item.IsReadOnly
        }).ToArray();
        object? active = null, summary = null;
        if (doc != null)
        {
            Rejection.Require(all.Count(item => ReferenceEquals(item, doc)) == 1,
                "STALE_DOCUMENT", "活动图与文档清单不一致。");
            var state = State(doc);
            var dbmod = Sys("DBMOD");
            bool quiescent = App.IsQuiescent;
            bool editorQuiescent = doc.Editor.IsQuiescent;
            object cmdNames = App.GetSystemVariable("CMDNAMES");
            bool idle = state.IsActive && state.CmdActive == 0 && state.Command == "" && quiescent
                && editorQuiescent && cmdNames is string { Length: 0 };
            if (withLayers && idle && state.IsNamed)
            {
                if (_justOne == null) Watch(doc, _documents.Open(doc));
                summary = Drawing.LayerSummary(doc.Database);
                Rejection.Require(ReferenceEquals(docs.MdiActiveDocument, doc) && _documents.IsActive(doc)
                    && _documents.Open(doc).Activation == state.ActivationId && IsTarget(doc, state.FullName)
                    && Sys("DBMOD") == dbmod && Sys("CMDACTIVE") == 0 && _documents.Open(doc).Revision == state.Revision,
                    "STALE_DOCUMENT", "读取期间目标或图纸状态发生变化。");
            }
            bool recording = doc.Database.UndoRecording;
            bool eligible = idle && !_eventFailure && !broker.Blocked && broker.PendingWriteId == null
                && !_slot.IsStalled && state.IsNamed && !state.IsReadOnly && recording
                && state.Unit is "mm" or "m" && (state.UndoCtl & 11) == 1 &&
                !broker.InspectionOnly && broker.Host.AllowsDrawing(state.FullName)
                && (broker.Host.Controlled ? ExistingDrawing(state.FullName)
                    : _fixtures != null && all.All(d => broker.Host.AllowsTest(d.Name)));
            active = new
            {
                target = new Target(state.SessionId, state.DocumentId, state.FullName,
                    state.IsModelSpace ? "model" : "layout", state.ActivationId),
                named = state.IsNamed,
                state.Revision,
                changeSequence = _subscriptions.TryGetValue(doc, out var subscribed) ? (long?)subscribed.Sequence : null,
                state.IsReadOnly,
                state.CmdActive,
                state.Command,
                state.UndoCtl,
                state.Unit,
                state.DocumentCount,
                state.IsActive,
                dbmod,
                insunits = Sys("INSUNITS"),
                layout = App.GetSystemVariable("CTAB"),
                ucs = doc.Editor.CurrentUserCoordinateSystem.ToArray(),
                quiescent,
                editorQuiescent,
                undoRecording = recording,
                cmdNames,
                backgroundPlot = App.GetSystemVariable("BACKGROUNDPLOT"),
                writeEnabled = eligible && state.IsModelSpace,
                viewportWriteEnabled = eligible && broker.Host.Controlled && !doc.Database.TileMode && Sys("CVPORT") == 1,
                tableWriteEnabled = eligible && (state.IsModelSpace ||
                    (broker.Host.Controlled && !doc.Database.TileMode && Sys("CVPORT") == 1))
            };
        }
        return new
        {
            documents,
            active,
            activeDatabasePath = doc?.Database.Filename,
            dwgTitled = doc == null ? null : App.GetSystemVariable("DWGTITLED"),
            summary,
            broker.InspectionOnly,
            controlledWrite = broker.Host.Controlled,
            autoSave = false,
            sandboxOnly = _fixtures != null,
            documentSequence = _documents.Sequence,
            blocked = broker.Blocked || _eventFailure,
            broker.PendingWriteId,
            undoableRequestId = _undo.Candidate(Revision),
            dispatchStalled = _slot.IsStalled,
            hostVersion = "26.2.0.1226",
            pluginVersion = Plugin.Extension.Version
        };
    }

    private static bool ExistingDrawing(string path)
    {
        try
        {
            var file = new FileInfo(path);
            return file.Exists && !file.IsReadOnly;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException)
        {
            return false;
        }
    }

    private (Document Document, DrawingState State) Check(Job job, string command = "")
    {
        Rejection.Require(Environment.CurrentManagedThreadId == _thread, "WRONG_THREAD", "拒绝在非宿主线程运行。");
        var doc = App.DocumentManager.MdiActiveDocument
            ?? throw new Rejection("NO_DOCUMENT", "没有活动图。");
        if (job.Request.Mutates || job.Request.Action is "validate" or "preview")
            Rejection.Require(!_eventFailure && !broker.Blocked, "WRITE_BLOCKED", "写入或文档事件状态异常。");
        Rejection.Require(ReferenceEquals(_watched, doc)
            && _documents.IsActive(doc), "WRONG_DOCUMENT", "活动图已变化，请重新绑定。");
        if (!job.Request.BoundRead && !broker.Host.Controlled)
        {
            Rejection.Require(_fixtures != null, "INSPECTION_ONLY", "当前会话仅允许只读查询。");
            foreach (Document item in App.DocumentManager)
                Rejection.Require(broker.Host.AllowsTest(item.Name), "WRONG_FIXTURE", "测试进程包含未授权文档。");
        }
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
        if (!state.IsModelSpace && (job.Request.PaperWrite || job.Request.Action == "undo"))
            Rejection.Require(!doc.Database.TileMode && Sys("CVPORT") == 1,
                "WRONG_SPACE", "仅允许在当前布局纸空间操作表格、视口或出图，浮动视口内不允许。");
        if (job.Host.Controlled && (job.Request.Mutates || job.Request.Action is "validate" or "preview"))
            Rejection.Require(ExistingDrawing(state.FullName), "READ_ONLY", "磁盘 DWG 不存在或不可写。");
        if (job.Request.Mutates || job.Request.Action == "validate")
            Rejection.Require(doc.Database.UndoRecording, "UNDO_UNAVAILABLE", "数据库未记录撤销。");
        if (command is ApplyCommand or UndoCommand)
            Rejection.Require(!App.DocumentManager.IsApplicationContext && doc.LockMode(true) is
                DocumentLockMode.Write or DocumentLockMode.ExclusiveWrite or DocumentLockMode.AutoWrite
                or DocumentLockMode.ProtectedAutoWrite, "NO_LOCK", "当前命令无已确认的文档写锁。");
        if (_fixtures != null) _fixtures.Check(state.FullName);
        return (doc, state);
    }

    private void OnIdle(object? sender, EventArgs e)
    {
        if (_inside) return;
        if (_watched != null && _subscriptions.TryGetValue(_watched, out var subscribed))
        {
            _inside = true;
            try { subscribed.Flush(); }
            catch (Exception error) { subscribed.Gap("flush_failed"); LogError(error); }
            finally { _inside = false; }
        }
        _undo.OnIdle(Revision);
        if (broker.Pending is not { } job) return;
        if (_slot.IsWaiting(job)) return;
        _inside = true;
        try
        {
            if (Environment.CurrentManagedThreadId != _thread)
                throw new Rejection("WRONG_THREAD", "Idle 与 NETLOAD 不在同一线程。");
            string? command = job.Request.Action switch
            {
                "apply" when !job.Request.FileOperation || job.Request.Method is "export_wmf" or "plot_pdf" => ApplyCommand,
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
            if (job.Request.Action == "preview")
                Binding.RequirePlotCopy(doc.IsReadOnly, Sys("DBMOD"));
            // Fixed command plus a generated dispatch ticket only. No user input.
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
        if (job.Request.Action is "status" or "discover" or "documents") return Status(job.Request.Action == "status");
        var (doc, state) = Check(job);
#if GCADAI_CONTROLLED
        if (job.Request.Action == "document") return DocumentOperation(doc, state, job);
        if (job.Request.Method == "export_selection") return ExportSelection(doc, state, job);
        if (job.Request.Method == "export_dxf") return ExportDxf(doc, state, job);
        if (job.Request.Method is "save" or "save_as") return Persist(doc, state, job);
#endif
        if (job.Request.Action == "export_copy") return ExportFixture(doc, state, job);
        if (job.Request.Action is "subscribe" or "changes")
        {
            if (!_subscriptions.TryGetValue(doc, out var subscription))
            {
                Rejection.Require(job.Request.Action == "subscribe", "NO_SUBSCRIPTION", "请先绑定并订阅本次打开的文档。");
                _subscriptions.Add(doc, subscription = new CadChanges(doc, state.DocumentId));
            }
            subscription.Flush();
            if (job.Request.Action == "subscribe")
                return new { state.DocumentId, state.ActivationId, state.Revision, subscription.Sequence };
            return subscription.Changes(state.DocumentId, job.Request.Since!.Value);
        }
        if (job.Request.Method != null) return ExtendedRead(doc, state, job);
        if (job.Request.Action == "validate")
        {
            int count = Drawing.Validate(doc.Database, job.Request);
            return new
            {
                validationId = _plans.Issue(job.Request, Revision),
                revision = Revision,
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
        if (!_slot.HasCommand(name)) return;
        _inside = true;
        try
        {
            var editor = App.DocumentManager.MdiActiveDocument?.Editor;
            if (editor == null) return;
            var answer = editor.GetString(new PromptStringOptions("\nGcadAI ") { AllowSpaces = false });
            if (answer.Status != PromptStatus.OK || _slot.Take(name, answer.StringResult) is not { } job) return;
            var tracked = job.Request.Mutates && _watched != null ? _subscriptions.GetValueOrDefault(_watched) : null;
            tracked?.BeforeJob(job.Request.RequestId, job.Request.Action == "undo");
            job.Run(j =>
            {
                var (doc, state) = Check(j, name);
                if (name == ApplyCommand)
                {
                    var digest = _plans.Consume(j.Request, state.Revision);
                    _undo.Clear();
                    _proof = null;
                    if (j.Request.Method != null)
                        return ExtendedApply(doc, state, j, digest);
                    return Drawing.Apply(doc, j, () => Check(j, name), (before, after) => _undo.Record(j, before, after, Revision));
                }
                if (name == UndoCommand)
                {
                    Rejection.Require(doc.Database.TransactionManager.NumberOfActiveTransactions == 0,
                        "OUTER_TRANSACTION", "禁止在活动事务内执行 U。");
                    void RunNative()
                    {
                        doc.Editor.Command("_.U");
                        Rejection.Require(ReferenceEquals(_watched, doc)
                            && ReferenceEquals(App.DocumentManager.MdiActiveDocument, doc),
                            "WRONG_DOCUMENT", "撤销期间文档发生变化。");
                    }
                    if (_proof != null) return UndoExtended(doc, j, _proof, RunNative);
                    var drawing = new Drawing(doc.Database);
                    return _undo.Execute(j, () => Revision, drawing.Read, () => Check(j, name), RunNative);
                }
                return name switch
                {
                    InputCommand => Prompt(doc, j),
                    PreviewCommand => PlotPreview.Export(doc, j, root),
                    _ => throw new Rejection("UNSUPPORTED", "无效的内部命令。")
                };
            }, LogError);
            if (tracked != null && job.Completion.IsCompletedSuccessfully)
                tracked.AfterJob(job.Completion.Result.Committed, job.Completion.Result.Ok);
        }
        finally { _inside = false; }
    }

    private object Prompt(Document doc, Job job)
    {
        if (job.Request.Options != null || job.Request.Kind is not ("point" or "twoPoints"))
        {
            try
            {
                string kind = job.Request.Kind == "twoPoints" ? "two_points" : job.Request.Kind!;
                return InputEngine.Prompt(doc, kind, job.Request.Options,
                    () => { job.CheckCancellation(); Check(job, InputCommand); });
            }
            catch (InputFault e) { throw new Rejection(e.Code, e.Message); }
        }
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
        causeMessage = e.GetBaseException().Message,
        causeStack = e.GetBaseException().StackTrace
    });
}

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
internal sealed class CadDispatcher(Broker broker, string root, Action<string, object> log)
{
    public const string ApplyCommand = "GCADAIM1APPLY";
    public const string InputCommand = "GCADAIM1INPUT";
    public const string PreviewCommand = "GCADAIM1PREVIEW";
    private const string TemplateHash = "7B84A7298D7798465015FD8AEDC5214A056B885D93C7FA2F748FBDAA5706FF54";
    private readonly int _thread = Environment.CurrentManagedThreadId;
    private readonly Plans _plans = new(TimeProvider.System);
    private Document? _watched;
    private string _documentId = "";
    private long _revision;
    private bool _inside;
    private (Job Job, string Name)? _scheduled;

    public void Attach()
    {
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
        try { Unwatch(); }
        catch (Exception error) { LogError(error); }
    }

    private void Unwatch()
    {
        var old = _watched;
        _watched = null;
        _documentId = "";
        if (old == null) return;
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

    private void Watch(Document doc)
    {
        if (ReferenceEquals(_watched, doc)) return;
        Unwatch();
        var db = doc.Database;
        _watched = doc;
        db.ObjectAppended += Changed;
        db.ObjectModified += Changed;
        db.ObjectErased += Erased;
        db.ObjectReappended += Changed;
        db.ObjectUnappended += Changed;
        _documentId = Guid.NewGuid().ToString("N");
        _revision = 0;
    }

    private static int Sys(string name) => Convert.ToInt32(App.GetSystemVariable(name));
    private static bool IsTarget(Document doc, string path) =>
        doc.IsNamedDrawing && string.Equals(doc.Name, path, StringComparison.OrdinalIgnoreCase)
        && string.Equals(doc.Database.Filename, path, StringComparison.OrdinalIgnoreCase);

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
                state.Revision, state.IsReadOnly, state.CmdActive, state.Command, state.UndoCtl, state.Unit,
                state.DocumentCount, state.IsActive, dbmod = Sys("DBMOD"), insunits = Sys("INSUNITS"),
                layout = App.GetSystemVariable("CTAB"), ucs = doc.Editor.CurrentUserCoordinateSystem.ToArray()
            };
        }
        return new { documents, active, broker.Host.SandboxPath, broker.Blocked,
            hostVersion = "26.2.0.1226", pluginVersion = GetType().Assembly.GetName().Version?.ToString() };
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
        Binding.Check(job.Host, job.Request, state, command);
        if (job.Request.Action is not ("query" or "verify")) CheckFixture(state.FullName);
        return (doc, state);
    }

    private void OnIdle(object? sender, EventArgs e)
    {
        if (_inside || broker.Pending is not { } job) return;
        if (_scheduled?.Job == job) return;
        _inside = true;
        try
        {
            if (Environment.CurrentManagedThreadId != _thread)
                throw new Rejection("WRONG_THREAD", "Idle 与 NETLOAD 不在同一线程。");
            string? command = job.Request.Action switch
            {
                "apply" => ApplyCommand, "prompt" => InputCommand, "preview" => PreviewCommand, _ => null
            };
            if (command == null)
            {
                job.Run(Read, LogError);
                return;
            }
            Rejection.Require(_scheduled == null, "DISPATCH_PENDING", "旧命令尚未返回，已拒绝排队。");
            var (doc, state) = Check(job);
            if (job.Request.Action == "apply")
                _plans.Consume(job.Request, state.Revision);
            // Only fixed command names. Never include input data in a command string.
            _scheduled = (job, command);
            doc.SendStringToExecute(command + " ", false, false, false);
        }
        catch (Exception error)
        {
            job.Run(_ => throw error, LogError);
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
            return new { validationId = _plans.Issue(job.Request, _revision), revision = _revision,
                modelCount = count, operationCount = job.Request.Operations!.Length };
        }
        if (job.Request.Action is "query" or "verify")
            return Drawing.Query(doc.Database, job.Request.Handles, state.Revision);
        throw new Rejection("UNSUPPORTED", "未知读取操作。");
    }

    public void ExecuteScheduled(string name)
    {
        if (_scheduled is not { } slot || slot.Name != name) return;
        _scheduled = null;
        var job = slot.Job;
        if (job.Phase != "queued") return;
        _inside = true;
        try
        {
            job.Run(j =>
            {
                var (doc, state) = Check(j, name);
                log("command", new { j.Request.RequestId, name, state.Revision, state.CmdActive,
                    state.Command, thread = Environment.CurrentManagedThreadId });
                return name switch
                {
                    ApplyCommand => Drawing.Apply(doc, j),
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

    private void LogError(Exception e) => log("cad_error", new { type = e.GetType().Name, e.Message, e.StackTrace });
}

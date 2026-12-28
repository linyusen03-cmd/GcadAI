using System.Text.Json;
using GcadAI.Core;
using GcadAI.Operations;
using GcadAI.Parameters;
using GcadAI.Protocol;
using Gssoft.Gscad.ApplicationServices;
using Gssoft.Gscad.DatabaseServices;
using App = Gssoft.Gscad.ApplicationServices.Core.Application;

namespace GcadAI.GstarCAD;

internal sealed partial class CadDispatcher
{
    private IChangeProof? _proof;

    private object ExportFixture(Document doc, DrawingState state, Job job)
    {
#if GCADAI_LAB_IO
        var request = job.Request;
        RequireVersion(doc, state, request);
        Rejection.Require(_fixtures?.CopySource == state.FullName && _fixtures.CopyDestination != null,
            "SCOPE_DENIED", "当前会话未获得合成支架副本的另存权限。");
        var args = request.Args!.Value;
        string[] fields = ["document_id", "if_revision", "space", "group_id", "group_etag", "destination"];
        Rejection.Require(args.EnumerateObject().Count() == fields.Length && fields.All(k => args.TryGetProperty(k, out _))
            && args.GetProperty("destination").ValueKind == JsonValueKind.String
            && args.GetProperty("destination").GetString() == _fixtures!.CopyDestination
            && args.GetProperty("group_id").ValueKind == JsonValueKind.String
            && args.GetProperty("group_id").GetString() == "rack-01"
            && args.GetProperty("group_etag").ValueKind == JsonValueKind.String,
            "BAD_OUTPUT", "仅允许本次明确指定的 D 支架与未占用的 G 路径。");
        void Confirm()
        {
            job.CheckCancellation();
            var current = Check(job).State;
            Rejection.Require(current == state && !broker.Blocked && broker.PendingWriteId == null
                && App.IsQuiescent && doc.Editor.IsQuiescent && !current.IsReadOnly
                && current.Unit == "mm" && current.IsModelSpace, "STALE_DOCUMENT", "目标状态已变化。");
        }
        try
        {
            return FrameExport.NewCopy(doc, state.FullName, _fixtures!.CopyDestination!, "rack-01",
                args.GetProperty("group_etag").GetString()!, Confirm, job.BeginExport);
        }
        catch (Fault error) { throw OperationError(error); }
#else
        throw new Rejection("SCOPE_DENIED", "常规插件不包含试验另存功能。");
#endif
    }

    // All methods take the outer v2 binding. Inner Bridge field names have no authority of their own.
    private static void RequireVersion(Document doc, DrawingState state, Request request)
    {
        var args = request.Args!.Value;
        string? space = args.GetProperty("space").GetString();
        string? layout = state.IsModelSpace ? "Model" : App.GetSystemVariable("CTAB") as string;
        Rejection.Require(space == layout && (state.IsModelSpace || Sys("CVPORT") == 1),
            "WRONG_SPACE", "请求空间必须与当前活动模型或图纸空间相同。");
        Rejection.Require(args.GetProperty("if_revision").GetInt64() == state.Revision,
            "STALE_READ", "数据已变化，请重新读取后再分页或预检。");
        Rejection.Require(doc.Database.TransactionManager.NumberOfActiveTransactions == 0,
            "OUTER_TRANSACTION", "存在外层事务，不能验证独立结果。");
    }

    private static T ReadTransaction<T>(Document doc, Func<Transaction, T> body)
    {
        using var tx = doc.Database.TransactionManager.StartTransaction();
        T value = body(tx);
        tx.Commit();
        return value;
    }

    private static IPreparedWrite Prepare(Document doc, Transaction tx, Request request) =>
        request.Method switch
        {
            "create_group" or "update_group" => GroupEngine.Prepare(doc, tx, request.Method, request.Args!.Value),
            "create_table" or "update_table" or "copy_table" or "trim_table" =>
                TableWorkflow.Prepare(doc, tx, request.Method, request.Args!.Value),
            "update_viewport" => ViewportWorkflow.Prepare(doc, tx, request.Args!.Value),
            "update_shared_definition" => SharedBlockBatch.Prepare(doc, tx, request.Args!.Value),
#if GCADAI_CONTROLLED
            "erase_entities" => new RemovalBatch(doc, tx, request.Args!.Value),
            "create_block" or "copy_block" or "rename_block" or "switch_blocks" =>
                BlockWorkflow.Prepare(doc, tx, request.Method, request.Args!.Value),
#endif
#if GCADAI_ERASE_TEST
            "erase_markers" => EraseBatch.Prepare(doc, tx, request.Args!.Value),
#endif
            _ => Engine.Prepare(doc, tx, request.Method!, request.Args!.Value)
        };

    private static Rejection OperationError(Fault fault)
    {
        var description = fault.Message;
        if (fault.Details.TryGetValue("index", out var index)) description += $" (index={index})";
        return new Rejection(fault.Kind, description);
    }

    private object ExtendedRead(Document doc, DrawingState state, Job job)
    {
        var request = job.Request;
        RequireVersion(doc, state, request);
        int mod = Sys("DBMOD");
        try
        {
            if (request.Action == "read")
            {
                var args = JsonSerializer.SerializeToElement(request.Args!.Value.EnumerateObject()
                    .Where(p => p.Name != "if_revision").ToDictionary(p => p.Name, p => p.Value), Wire.Json);
                var result = ReadTransaction(doc, tx => request.Method switch
                {
                    "read_group" => GroupEngine.Read(doc, tx, request.Method, args),
                    "read_table" => TableWorkflow.Read(doc, tx, args),
                    "read_viewports" => ViewportWorkflow.Read(doc, tx, args),
                    "plot_catalog" => PlotCatalog.Read(doc, args),
                    "inspect_shared_block" => SharedBlockBatch.Inspect(doc, tx, args),
                    _ => Engine.Read(doc, tx, request.Method!, args)
                });
                CheckStable();
                return new { state.Revision, result };
            }
            object preview;
#if GCADAI_CONTROLLED
            if (request.Method == "reassociate_dimension") preview = DimensionPreview(doc, state, request);
            else if (request.Method == "export_wmf") preview = WmfPreview(doc, state, request);
            else if (request.Method == "plot_pdf") preview = PdfPreview(doc, state, request);
            else
#endif
                preview = ReadTransaction(doc, tx => Prepare(doc, tx, request).Preview());
            CheckStable();
            return PlanResult(request, state, preview);
        }
        catch (Fault e) { throw OperationError(e); }

        void CheckStable()
        {
            var now = Check(job).State;
            Rejection.Require(now.Revision == state.Revision && Sys("DBMOD") == mod,
                "STALE_READ", "查询或预检期间图纸状态变化，已丢弃结果。");
        }
    }

    private object PlanResult(Request request, DrawingState state, object preview)
    {
        string digest = Wire.Digest(preview);
        string validationId = _plans.Issue(request, state.Revision, digest);
        if (broker.Host.Controlled && Wire.ApprovalMethods.Contains(request.Method))
            return new { validationId, state.Revision, preview, approvalRequired = true, previewDigest = digest };
        return new { validationId, state.Revision, preview };
    }

    private object ExtendedApply(Document doc, DrawingState state, Job job, string? approvedDigest)
    {
        var request = job.Request;
        RequireVersion(doc, state, request);
#if GCADAI_CONTROLLED
        if (request.Method == "reassociate_dimension") return RepairDimension(doc, state, job, approvedDigest);
        if (request.Method == "export_wmf") return ExportWmf(doc, state, job, approvedDigest);
        if (request.Method == "plot_pdf") return PublishPdf(doc, state, job, approvedDigest);
#endif
        IPreparedWrite? prepared = null;
        bool started = false, commitEntered = false;
        Exception? problem = null;
        var tx = doc.Database.TransactionManager.StartTransaction();
        try
        {
            try
            {
                prepared = Prepare(doc, tx, request);
                Rejection.Require(approvedDigest != null && Wire.Digest(prepared.Preview()) == approvedDigest,
                    "STALE_PLAN", "重新预演的内容或影响范围不一致。");
                job.CheckCancellation();
                Rejection.Require(Revision == state.Revision, "STALE_PLAN", "写入前图纸变化。");
                started = true;
                prepared.Apply();
                prepared.Check(doc, tx);
                job.CheckCancellation();
                Check(job, ApplyCommand);
                // GstarCAD defers the dirty bit on viewport-only edits until the
                // transaction closes. Keep the full precommit scope check above
                // and the independent read, DBMOD and undo checks below.
                if (request.Method == "update_viewport")
                {
                    doc.TransactionManager.QueueForGraphicsFlush();
                    log("viewport_precommit", new { request.RequestId, dbmod = Sys("DBMOD") });
                }
                else Drawing.MarkGraphics(doc);
                job.BeginCommit();
                commitEntered = true;
                tx.Commit();
                job.MarkCommitted();
            }
            catch (Exception error) { problem = error; }

            // Do native teardown outside a managed exception handler.
            if (problem != null && !commitEntered)
            {
                try { tx.Abort(); }
                catch (Exception e) { throw new TransactionCleanupException(e); }
            }
        }
        finally
        {
            try { tx.Dispose(); }
            catch (Exception e) { throw new TransactionCleanupException(e); }
        }
        if (problem != null)
        {
            log("batch_failed", new
            {
                request.RequestId,
                request.Method,
                started,
                commitEntered,
                type = problem.GetType().Name,
                problem.Message,
                problem.StackTrace
            });
            if (started && !commitEntered)
            {
                try
                {
                    if (!ReadTransaction(doc, check => prepared!.Restored(doc, check)))
                        throw new InvalidDataException("未能核实所有受影响对象已恢复。");
                }
                catch (Exception e) { throw new TransactionCleanupException(e); }
            }
            if (problem is Fault fault && !commitEntered) throw OperationError(fault);
            System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(problem).Throw();
        }

        Check(job, ApplyCommand);
        var writer = prepared!;
        var proof = writer.DetachProof();
        bool changed = ReadTransaction(doc, read =>
        {
            writer.Check(doc, read);
            // Identical edits must never grant an undo of a preceding user action.
            if (request.Method is "create_group" or "update_group") return true;
            return !proof.Restored(doc, read);
        });
        var receipt = writer.Receipt(request.ValidationId!);
        if (request.Method == "update_viewport")
            log("viewport_committed", new { request.RequestId, dbmod = Sys("DBMOD") });
        Drawing.RequireDirty();
        if (changed)
        {
            _proof = proof;
            _undo.RecordExternal(job, Revision);
        }
        doc.Editor.UpdateScreen();
        return new { verified = true, changed, receipt, revision = Revision };
    }

    private object UndoExtended(Document doc, Job job, IChangeProof proof, Action runNative)
    {
        try
        {
            _undo.ExecuteExternal(job, () => Revision, () => ReadTransaction(doc, tr => proof.Unchanged(doc, tr)),
                () => Check(job, UndoCommand), runNative, () => ReadTransaction(doc, tr => proof.Restored(doc, tr)));
            _proof = null;
            return new { undone = true, job.Request.ReferenceId, verified = true, revision = Revision };
        }
        catch (Fault e) { throw OperationError(e); }
    }
}

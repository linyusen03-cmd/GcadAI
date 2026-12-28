#if GCADAI_CONTROLLED
using GcadAI.Core;
using GcadAI.Operations;
using GcadAI.Protocol;
using Gssoft.Gscad.ApplicationServices;
using Gssoft.Gscad.DatabaseServices;
using Gssoft.Gscad.EditorInput;
using Gssoft.Gscad.Geometry;
using App = Gssoft.Gscad.ApplicationServices.Core.Application;
using EntitySnapshot = GcadAI.Operations.Snapshot;

namespace GcadAI.GstarCAD;

internal sealed partial class CadDispatcher
{
    private sealed record DimImage(string Association, Obj Dimension, Obj Original, Obj Target,
        string OtherDigest, int OtherCount, string Invariants);
    private sealed record DimPlan(Obj Args, ObjectId Id, Point3d Start, Point3d End,
        DimImage Before, int Dbmod, object View, object Preview);

    private static ObjectId[] DimReactors(Entity entity)
    {
        using var links = entity.GetPersistentReactorIds();
        return links?.Cast<ObjectId>().ToArray() ?? [];
    }

    private static string DimensionLink(DrawingContext c, AlignedDimension dim, Line linked, Line free)
    {
        Rejection.Require(!dim.ExtensionDictionary.IsNull && linked.ExtensionDictionary.IsNull &&
            free.ExtensionDictionary.IsNull, "PROTECTED_ASSOCIATION", "标注关联词典缺失或直线具有附加数据。");
        var dict = c.Read<DBDictionary>(dim.ExtensionDictionary);
        Rejection.Require(dict.Count == 1 && dict.Contains("ACAD_DIMASSOC"),
            "PROTECTED_ASSOCIATION", "标注必须只有一个已知的原生尺寸关联项。");
        var link = dict.GetAt("ACAD_DIMASSOC");
        Rejection.Require(!link.IsNull && link.IsValid && !link.IsEffectivelyErased &&
            link.ObjectClass.Name == "AcDbDimAssoc" && link.ObjectClass.DxfName == "DIMASSOC" &&
            DimReactors(dim).SequenceEqual([link]) && DimReactors(linked).SequenceEqual([link])
            && DimReactors(free).Length == 0,
            "PROTECTED_ASSOCIATION", "原生尺寸关联不能唯一对应指定直线，或存在额外依赖。");
        return link.Handle.ToString();
    }

    private static DimImage ReadDimImage(Document doc, Transaction tx, Obj args, bool repaired,
        double guard = 0, bool detached = false)
    {
        var c = new DrawingContext(doc, tx, args);
        T Member<T>(string key) where T : Entity
        {
            var item = args.Map(key);
            item.Only("handle", "etag");
            var handle = item.Str("handle");
            var row = c.Find(DrawingContext.HandleValue(handle));
            Rejection.Require(row != null && row.GetType() == typeof(T) && row.Visible && !row.HasFields &&
                !row.IsAProxy && !row.IsErased && row.Handle.ToString() == handle,
                "PROTECTED_OBJECT", "指定对象必须是可见、普通、无字段的模型空间直线或对齐标注。");
            using var xdata = row!.XData;
            Rejection.Require(xdata == null, "PROTECTED_OBJECT", "不能改动带有扩展数据的对象。");
            c.WritableLayer(row.Layer);
            return (T)row;
        }
        var dim = Member<AlignedDimension>("dimension");
        var old = Member<Line>("original");
        var target = Member<Line>("target_line");
        var linked = repaired ? target : old;
        var free = repaired ? old : target;
        static bool Flat(Line l) => l.Thickness == 0 && l.Normal.IsEqualTo(Vector3d.ZAxis)
            && l.StartPoint.Z == 0 && l.EndPoint.Z == 0 && l.Length > 1e-6;
        Rejection.Require(old.ObjectId != target.ObjectId && Flat(old) && Flat(target) &&
            dim.Normal.IsEqualTo(Vector3d.ZAxis) && dim.UsingDefaultTextPosition &&
            string.IsNullOrEmpty(dim.DimensionText) && dim.Dimlfac == 1 &&
            dim.XLine1Point.DistanceTo(linked.StartPoint) <= 1e-7 &&
            dim.XLine2Point.DistanceTo(linked.EndPoint) <= 1e-7 &&
            Math.Abs(dim.Measurement - linked.Length) <= 1e-7,
            "DIM_GEOMETRY", "标注定义点、方向、量测值或几何平面不满足重绑条件。");
        if (detached)
        {
            Rejection.Require(old.ExtensionDictionary.IsNull && target.ExtensionDictionary.IsNull &&
                (dim.ExtensionDictionary.IsNull || c.Read<DBDictionary>(dim.ExtensionDictionary).Count == 0),
                "DETACH_FAILED", "解除后仍存在关联词典项或直线附加数据。");
            foreach (var row in new Entity[] { dim, old, target })
                Rejection.Require(DimReactors(row).Length == 0, "DETACH_FAILED",
                    $"解除后对象 {row.Handle} 仍有持久反应器。");
        }
        var association = detached ? "" : DimensionLink(c, dim, linked, free);
        var others = new SortedDictionary<long, string>();
        foreach (ObjectId id in c.Owner)
        {
            if (id.IsErased) continue;
            var entity = c.Read<Entity>(id);
            if (guard > 0 && id != target.ObjectId)
            {
                var box = entity.GeometricExtents;
                bool Outside(Point3d p) => p.X < box.MinPoint.X - guard || p.X > box.MaxPoint.X + guard
                    || p.Y < box.MinPoint.Y - guard || p.Y > box.MaxPoint.Y + guard;
                Rejection.Require(Outside(target.StartPoint) && Outside(target.EndPoint),
                    "AMBIGUOUS_SNAP", "目标端点的捕捉区域内存在其他对象的范围。");
            }
            if (id == dim.ObjectId || id == old.ObjectId || id == target.ObjectId) continue;
            Rejection.Require(others.Count < 10000 && !entity.IsAProxy, "UNSUPPORTED_CONTEXT",
                "无法完整核对未指定的对象。");
            var reactors = DimReactors(entity);
            Rejection.Require(reactors.All(r => r.Handle.ToString() != association),
                "PROTECTED_ASSOCIATION", "该标注还与其他对象关联。");
            others.Add(id.Handle.Value, Wire.Digest(new
            {
                etag = EntitySnapshot.EntityData(c, entity)["etag"],
                links = reactors.Select(r => r.Handle.ToString()).Order(StringComparer.Ordinal).ToArray()
            }));
        }
        var dimension = EntitySnapshot.EntityData(c, dim);
        var stable = new Obj(dimension);
        foreach (var key in new[] { "etag", "start", "end", "dim_line_point", "text_position", "measurement" })
            stable.Remove(key);
        return new DimImage(association, dimension, EntitySnapshot.EntityData(c, old),
            EntitySnapshot.EntityData(c, target), Wire.Digest(others), others.Count, stable.Digest());
    }

    private DimPlan PlanDimension(Document doc, DrawingState state, Request request, bool detached = false)
    {
        RequireVersion(doc, state, request);
        long revision = Revision;
        var args = Json.Import(request.Args!.Value);
        args.Only("document_id", "space", "if_revision", "expected_insunits", "dimension", "original", "target_line");
        var db = doc.Database;
        var ed = doc.Editor;
        Rejection.Require(request.Method == "reassociate_dimension" && state.IsModelSpace && state.Unit == "mm" &&
            request.Coordinates is { Frame: "WCS", Unit: "mm" } && args.Str("document_id") == state.DocumentId &&
            args.Int("expected_insunits", 1, 255) == 4 && db.Insunits == UnitsValue.Millimeters &&
            db.DimAssoc == 2 && !db.IsPartiallyOpened && !doc.IsReadOnly && !ed.IsDragging &&
            ed.CurrentUserCoordinateSystem.IsEqualTo(Matrix3d.Identity), "UNSUPPORTED_CONTEXT",
            "需完整打开的毫米模型空间、世界坐标系和 DIMASSOC=2。");
        var pick = ed.SelectImplied();
        using var selection = pick.Value;
        Rejection.Require(pick.Status is PromptStatus.None or PromptStatus.Error && selection == null
            && Sys("PICKFIRST") == 1, "SELECTION_ACTIVE", "请先清空预选集。");
        using var view = ed.GetCurrentView();
        Rejection.Require(!view.PerspectiveEnabled && view.ViewDirection.GetNormal().IsEqualTo(Vector3d.ZAxis)
            && Math.Abs(view.ViewTwist) <= 1e-9 && view.Width > 0 && view.Height > 0, "UNSUPPORTED_VIEW",
            "需无扭转的世界坐标俯视图。");
        int aperture = Sys("APERTURE"), viewport = Sys("CVPORT"), dbmod = Sys("DBMOD");
        var center = view.Target + new Vector3d(view.CenterPoint.X, view.CenterPoint.Y, 0);
        double half = Math.Min(view.Width, view.Height) / 4;
        var a = ed.PointToScreen(center, viewport);
        var b = ed.PointToScreen(center + new Vector3d(half, half, 0), viewport);
        double pixels = Math.Min(Math.Abs(b.X - a.X), Math.Abs(b.Y - a.Y));
        Rejection.Require(aperture > 0 && double.IsFinite(pixels) && pixels > 2 * aperture,
            "AMBIGUOUS_SNAP", "视图和捕捉靶框的换算不可用。");
        double guard = 2 * aperture * half / pixels;
        using var tx = db.TransactionManager.StartTransaction();
        var before = ReadDimImage(doc, tx, args, false, guard, detached);
        foreach (var (key, snapshot) in new[] { ("dimension", before.Dimension),
                     ("original", before.Original), ("target_line", before.Target) })
            Rejection.Require(args.Map(key).Str("etag", null, 64) == (string)snapshot["etag"],
                "STALE_ENTITY", "指定对象的内容已变化。");
        var start = new Point3d((double[])before.Target["start"]);
        var end = new Point3d((double[])before.Target["end"]);
        bool Visible(Point3d p) => Math.Abs(p.X - center.X) + guard < view.Width / 2 &&
            Math.Abs(p.Y - center.Y) + guard < view.Height / 2;
        Rejection.Require(Visible(start) && Visible(end) && start.DistanceTo(end) > 2 * guard,
            "AMBIGUOUS_SNAP", "目标直线的两端必须在视图内，且捕捉靶框不能重叠。");
        var id = db.GetObjectId(false, new Handle(DrawingContext.HandleValue(args.Map("dimension").Str("handle"))), 0);
        tx.Commit();
        var environment = new { viewport, center = center.ToArray(), width = view.Width, height = view.Height,
            aperture, osmode = Sys("OSMODE"), osnapcoord = Sys("OSNAPCOORD"), guard };
        var preview = new
        {
            dry_run = true, committed = false, affected_count = 1, method = request.Method,
            document_id = state.DocumentId, path = state.FullName, activation = state.ActivationId,
            revision = state.Revision, dbmod, space = "Model", unit = state.Unit,
            dimension = before.Dimension, original = before.Original, target_line = before.Target,
            original_association = before.Association, expected_measurement = before.Target["length"],
            changes = new[] { "association", "extension_points", "measurement", "dimension_line_and_text_position" },
            non_target_count = before.OtherCount, non_target_digest = before.OtherDigest,
            view = environment, native_steps = new[] { "DIMDISASSOCIATE", "DIMREASSOCIATE" },
            partial_change_possible = true
        };
        Rejection.Require(dbmod == Sys("DBMOD") && revision == Revision && (detached || revision == state.Revision),
            "STALE_PLAN", "核对关联时图纸发生变化。");
        return new DimPlan(args, id, start, end, before, dbmod, environment, preview);
    }

    private object DimensionPreview(Document doc, DrawingState state, Request request) =>
        PlanDimension(doc, state, request).Preview;

    private object RepairDimension(Document doc, DrawingState state, Job job, string? approvedDigest)
    {
        DimPlan plan;
        try { plan = PlanDimension(doc, state, job.Request); }
        catch (Fault e) { throw OperationError(e); }
        Rejection.Require(approvedDigest != null && job.Request.Approval?.PreviewDigest == approvedDigest &&
            Wire.Digest(plan.Preview) == approvedDigest, "STALE_PLAN", "关联、捕捉环境或影响范围已变化。");
        string step = "detach";
        try
        {
            using (var selected = SelectDimension(plan.Id))
            {
                Rejection.Require(Check(job, ApplyCommand).State == state && Sys("DBMOD") == plan.Dbmod &&
                    doc.Database.TransactionManager.NumberOfActiveTransactions == 0,
                    "STALE_PLAN", "命令目标或活动图变化。");
                job.BeginCommit();
                RunDimensionCommand(doc, plan, selected, detach: true);
            }
            // A direct reassociation on 26.2 can leave both lines attached to
            // the same native reactor. Read the fully detached state first.
            step = "verify_detached";
            var midway = Check(job, ApplyCommand).State;
            Rejection.Require((midway with { Revision = state.Revision }) == state,
                "STALE_PLAN", "解除后活动图或上下文发生变化。");
            var empty = PlanDimension(doc, state, job.Request, detached: true);
            Rejection.Require(empty.Id == plan.Id && Wire.Digest(empty.View) == Wire.Digest(plan.View) &&
                Wire.Digest(empty.Before with { Association = plan.Before.Association }) == Wire.Digest(plan.Before),
                "DETACH_FAILED", "解除后几何、样式、未指定对象或捕捉环境发生变化。");
            step = "rebind";
            using (var selected = SelectDimension(plan.Id))
            {
                Rejection.Require(Check(job, ApplyCommand).State == midway && Sys("DBMOD") == empty.Dbmod &&
                    doc.Database.TransactionManager.NumberOfActiveTransactions == 0,
                    "STALE_PLAN", "重绑前活动图发生变化。");
                RunDimensionCommand(doc, plan, selected, detach: false);
            }
            job.MarkCommitted();
            step = "verify_rebound";
            Check(job, ApplyCommand);
            var after = ReadTransaction(doc, tx => ReadDimImage(doc, tx, plan.Args, true));
            Rejection.Require(after.OtherDigest == plan.Before.OtherDigest && after.Invariants == plan.Before.Invariants &&
                after.Original.Digest() == plan.Before.Original.Digest() && after.Target.Digest() == plan.Before.Target.Digest(),
                "VERIFY_FAILED", "直线、标注格式或未指定的对象发生变化。");
            Drawing.RequireDirty();
            doc.Editor.UpdateScreen();
            _proof = new DimensionProof(plan.Args, Wire.Digest(plan.Before), Wire.Digest(after));
            _undo.RecordExternal(job, Revision);
            return new
            {
                verified = true, changed = true, revision = Revision,
                receipt = new
                {
                    dry_run = false, committed = true, affected_count = 1, method = job.Request.Method,
                    validation_id = job.Request.ValidationId, before = plan.Before, detached_verified = true, after
                }
            };
        }
        catch (Exception error)
        {
            log("dimension_repair_failed", new { job.Request.RequestId, step, job.Phase,
                type = error.GetType().Name, reason = error is Rejection r ? r.Code : null,
                error.Message, error.StackTrace });
            throw;
        }
    }

    private static SelectionSet SelectDimension(ObjectId id)
    {
        var selection = SelectionSet.FromObjectIds([id]);
        if (selection.Count == 1 && selection.GetObjectIds().Single() == id) return selection;
        selection.Dispose();
        throw new Rejection("SELECTION_MISMATCH", "原生选择集与指定标注不符。");
    }

    private static void RunDimensionCommand(Document doc, DimPlan plan, SelectionSet selection, bool detach)
    {
        string command = detach ? "DIMDISASSOCIATE" : "DIMREASSOCIATE";
        int starts = 0, ends = 0;
        bool unexpected = false;
        void Start(object sender, CommandEventArgs e)
        {
            if (!string.Equals(e.GlobalCommandName, command, StringComparison.OrdinalIgnoreCase)) unexpected = true;
            starts++;
        }
        void End(object sender, CommandEventArgs e)
        {
            if (!string.Equals(e.GlobalCommandName, command, StringComparison.OrdinalIgnoreCase)) unexpected = true;
            ends++;
        }
        void Stop(object sender, CommandEventArgs e) => unexpected = true;
        doc.CommandWillStart += Start;
        doc.CommandEnded += End;
        doc.CommandFailed += Stop;
        doc.CommandCancelled += Stop;
        try
        {
            try
            {
                if (detach) doc.Editor.Command("_.DIMDISASSOCIATE", selection, "");
                else doc.Editor.Command("_.DIMREASSOCIATE", selection, "", "_END", plan.Start, "_END", plan.End);
            }
            finally
            {
                if (starts == 1 && ends == 0 && !unexpected && doc.IsActive &&
                    ReferenceEquals(doc, App.DocumentManager.MdiActiveDocument) &&
                    string.Equals(doc.CommandInProgress, command, StringComparison.OrdinalIgnoreCase))
                {
                    unexpected = true;
                    doc.Editor.Command();
                }
            }
            if (unexpected || starts != 1 || ends != 1)
                throw new InvalidOperationException($"未能确认 {command} 已正常结束，开始 {starts} 次、结束 {ends} 次。");
        }
        finally
        {
            doc.CommandWillStart -= Start;
            doc.CommandEnded -= End;
            doc.CommandFailed -= Stop;
            doc.CommandCancelled -= Stop;
        }
    }

    private sealed class DimensionProof(Obj args, string before, string after) : IChangeProof
    {
        public bool Unchanged(Document doc, Transaction tx) => Wire.Digest(ReadDimImage(doc, tx, args, true)) == after;
        public bool Restored(Document doc, Transaction tx) => Wire.Digest(ReadDimImage(doc, tx, args, false)) == before;
    }
}
#endif

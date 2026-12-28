using System.Text.Json;
using Gssoft.Gscad.ApplicationServices;
using Gssoft.Gscad.DatabaseServices;
using Gssoft.Gscad.Geometry;
using static GcadAI.Operations.DrawingContext;
using App = Gssoft.Gscad.ApplicationServices.Core.Application;

namespace GcadAI.Operations;

internal sealed class ViewportWorkflow : IPreparedWrite
{
    private readonly DrawingContext original;
    private readonly State before;
    private readonly string handle;
    private readonly Obj expected;
    private readonly Obj sheet;
    private readonly int originalDbmod;
    private readonly Point2d center;
    private readonly Point3d paperCenter;
    private readonly double scale;
    private Evidence? proof;
    private bool verified;
    public int AffectedCount => 1;

    private sealed record State(string Layout, string Topology, Obj Rows, string Digest)
    {
        public Obj Find(string handle) => Rows.Get(handle) as Obj
            ?? throw new Fault("NOT_FOUND", "当前布局没有指定视口。");
        public string Other(string handle)
        {
            var rows = new Obj(Rows);
            rows.Remove(handle);
            return rows.Digest();
        }
    }

    // Public view_center is DCS, not the center of the viewport rectangle in paper coordinates.
    private static Obj Row(Viewport vp)
    {
        var row = new Obj
        {
            ["handle"] = Hex(vp.Handle), ["number"] = vp.Number, ["primary"] = vp.Number == 1,
            ["layer"] = vp.Layer, ["on"] = vp.On, ["locked"] = vp.Locked,
            ["center"] = vp.CenterPoint.ToArray(), ["width"] = vp.Width, ["height"] = vp.Height,
            ["view_center"] = vp.ViewCenter.ToArray(), ["custom_scale"] = vp.CustomScale,
            ["view_height"] = vp.ViewHeight, ["direction"] = vp.ViewDirection.ToArray(),
            ["view_target"] = vp.ViewTarget.ToArray(), ["twist_angle"] = vp.TwistAngle * Angles.Degrees,
            ["clipped"] = vp.NonRectClipOn, ["perspective"] = vp.PerspectiveOn
        };
        row["etag"] = row.Digest();
        return row;
    }

    private static State Capture(DrawingContext c)
    {
        if (c.Db.IsPartiallyOpened || c.Db.TileMode || c.Db.CurrentSpaceId != c.Owner.ObjectId ||
            c.Owner.LayoutId.IsNull || c.Space != App.GetSystemVariable("CTAB") as string ||
            Convert.ToInt32(App.GetSystemVariable("CVPORT")) != 1)
            throw new Fault("WRONG_SPACE", "请绑定当前布局纸空间并退出浮动视口。");
        var layout = c.Read<Layout>(c.Owner.LayoutId);
        if (layout.ModelType || layout.LayoutName != c.Space || layout.BlockTableRecordId != c.Owner.ObjectId)
            throw new Fault("WRONG_SPACE", "布局与纸空间记录不符。");
        var rows = new Obj();
        var topology = new Obj();
        int n = 0;
        foreach (ObjectId id in c.Owner)
        {
            if (id.IsNull || id.IsErased) continue;
            if (++n > 100000) throw new Fault("SCAN_LIMIT", "当前布局超过十万对象。");
            if (id.ObjectClass.DxfName != "VIEWPORT") continue;
            var vp = c.Read<Viewport>(id);
            if (vp.OwnerId != c.Owner.ObjectId || rows.Count >= 256)
                throw new Fault("VIEWPORT_TOPOLOGY", "视口归属异常或超过 256 个。");
            string h = Hex(vp.Handle);
            rows.Add(h, Row(vp));
            topology.Add(h, vp.Number);
        }
        if (topology.Values.Count(n => (int)n == 1) != 1)
            throw new Fault("VIEWPORT_TOPOLOGY", "未能唯一确认主视口。");
        var stamp = new Obj
        {
            ["layout"] = Hex(layout.Handle), ["space"] = c.Space, ["owner"] = Hex(c.Owner.Handle),
            ["viewport_numbers"] = topology
        };
        string key = stamp.Digest();
        stamp["rows"] = rows;
        return new State(Hex(layout.Handle), key, rows, stamp.Digest());
    }

    internal static JsonElement Read(Document doc, Transaction tx, JsonElement args)
    {
        var p = Json.Import(args);
        p.Only("document_id", "space");
        var c = new DrawingContext(doc, tx, p);
        var state = Capture(c);
        var result = c.Envelope();
        result["layout_handle"] = state.Layout;
        result["topology_etag"] = state.Topology;
        result["viewports"] = state.Rows.Values.Cast<Obj>().OrderBy(x => (int)x["number"]).ToArray();
        result["insunits"] = (int)c.Db.Insunits;
        return Json.Export(result);
    }

    internal static IPreparedWrite Prepare(Document doc, Transaction tx, JsonElement args) =>
        new ViewportWorkflow(doc, tx, Json.Import(args));

    private ViewportWorkflow(Document doc, Transaction tx, Obj p)
    {
        p.Only("document_id", "space", "if_revision", "expected_insunits", "layout_handle",
            "topology_etag", "handle", "etag", "before", "set", "sheet");
        original = new DrawingContext(doc, tx, p);
        if (doc.IsReadOnly || p.Get("if_revision") is not long revision || revision < 0 ||
            p.Int("expected_insunits", 1, 255) != (int)original.Db.Insunits)
            throw new Fault("WRONG_DOCUMENT", "要求可写布局、有效版本及一致的单位。");
        before = Capture(original);
        if (before.Layout != p.Str("layout_handle") || before.Topology != p.Str("topology_etag"))
            throw new Fault("VIEWPORT_TOPOLOGY", "布局身份或视口清单已变化。");
        handle = p.Str("handle", null, 16);
        var row = before.Find(handle);
        if (row.Bool("primary")) throw new Fault("PRIMARY_VIEWPORT", "禁止修改布局主视口。");
        var vp = Find(original);
        if (vp.Number <= 1 || !vp.On || vp.PerspectiveOn || vp.NonRectClipOn || !vp.NonRectClipEntityId.IsNull
            || !vp.ViewDirection.IsEqualTo(Vector3d.ZAxis) || Math.Abs(vp.TwistAngle) > 1e-10 ||
            !double.IsFinite(vp.CustomScale) || vp.CustomScale <= 0 || vp.Height <= 0 || vp.Width <= 0)
            throw new Fault("PROTECTED_VIEWPORT", "仅支持已启用的矩形正俯视浮动视口。");
        original.WritableLayer(vp.Layer);
        originalDbmod = Convert.ToInt32(App.GetSystemVariable("DBMOD"));
        var selected = doc.Editor.SelectImplied();
        using var implied = selected.Value;
        if (implied != null || selected.Status is not (Gssoft.Gscad.EditorInput.PromptStatus.None or Gssoft.Gscad.EditorInput.PromptStatus.Error))
            throw new Fault("SELECTION_ACTIVE", "请清空预选集后再修改视口。");
        sheet = p.Map("sheet");
        sheet.Only("title_handle", "code");
        CheckSheet(original);
        var prior = p.Map("before");
        prior.Only("view_center", "custom_scale", "locked");
        if (prior.Count != 3 || p.Str("etag") != row.Str("etag") ||
            Verification.Difference(prior, row, 0) != null)
            throw new Fault("STALE_VIEWPORT", "视口原值、显示锁或版本不符。");
        var edit = p.Map("set");
        edit.Only("view_center", "custom_scale", "center");
        paperCenter = vp.CenterPoint;
        if (edit.Has("center"))
        {
            var position = edit.List("center", 3, 3);
            paperCenter = new Point3d(Obj.Number(position[0], "x"), Obj.Number(position[1], "y"), Obj.Number(position[2], "z"));
            if (paperCenter.Z != vp.CenterPoint.Z)
                throw new Fault("PROTECTED_VIEWPORT", "不可改变视口纸面标高。");
        }
        var xy = edit.List("view_center", 2, 2);
        center = new Point2d(Obj.Number(xy[0], "x"), Obj.Number(xy[1], "y"));
        scale = edit.Num("custom_scale", null, 1e-8, 1e6);
        if (vp.CenterPoint.DistanceTo(paperCenter) < 1e-9 && vp.ViewCenter.GetDistanceTo(center) < 1e-9 &&
            Math.Abs(vp.CustomScale - scale) < 1e-12)
            throw new Fault("NO_CHANGES", "视口没有实际变化。");
        expected = new Obj(row);
        expected.Remove("etag");
        expected["view_center"] = center.ToArray();
        expected["center"] = paperCenter.ToArray();
        expected["custom_scale"] = scale;
        expected["view_height"] = vp.Height / scale;
    }

    private void CheckSheet(DrawingContext c)
    {
        var code = sheet.Str("code", null, 80);
        var title = c.Find(HandleValue(sheet.Str("title_handle"))) as DBText;
        if (title == null || title.GetType() != typeof(DBText) || title.HasFields || !title.Visible ||
            code != title.TextString || string.IsNullOrWhiteSpace(code) || code.Any(char.IsControl))
            throw new Fault("WRONG_SHEET", "图号文字不在本布局或原值不符。");
    }

    internal void VerifyModification()
    {
        int current = Convert.ToInt32(App.GetSystemVariable("DBMOD"));
        if ((current & originalDbmod) != originalDbmod || (current & 5) == 0)
            throw new Fault("DIRTY_FLAG_MISSING", "视口修改后未保留原状态或主数据库与数据库变量均未标记修改。");
    }

    private Viewport Find(DrawingContext c) => c.Find(HandleValue(handle)) as Viewport
        ?? throw new Fault("NOT_FOUND", "视口已关闭或不属于此布局。");

    private Obj Summary()
    {
        var row = original.Envelope();
        row["method"] = "update_viewport";
        row["sheet"] = sheet;
        row["dbmod_before"] = originalDbmod;
        row["affected_count"] = 1;
        row["layout_handle"] = before.Layout;
        row["topology_etag"] = before.Topology;
        row["handle"] = handle;
        row["before"] = before.Find(handle);
        row["expected"] = expected;
        return row;
    }

    public JsonElement Preview()
    {
        var row = Summary();
        row["dry_run"] = true;
        row["committed"] = false;
        return Json.Export(row);
    }

    public void Apply()
    {
        if (Capture(original).Digest != before.Digest)
            throw new Fault("STALE_VIEWPORT", "执行前视口状态变化。");
        var vp = (Viewport)original.Tx.GetObject(Find(original).ObjectId, OpenMode.ForWrite);
        bool locked = vp.Locked;
        try
        {
            if (locked) vp.Locked = false;
            if (vp.Locked) throw new Fault("VIEWPORT_LOCK", "宿主未解除显示锁。");
            vp.CustomScale = scale;
            vp.ViewCenter = center;
            if (vp.CenterPoint != paperCenter) vp.CenterPoint = paperCenter;
            vp.RecordGraphicsModified(true);
            vp.UpdateDisplay();
            var id = vp.ObjectId;
            vp.DowngradeOpen();
            RestoreLock(original.Doc, id, locked);
        }
        finally
        {
            if (vp.Locked != locked)
            {
                var restore = (Viewport)original.Tx.GetObject(vp.ObjectId, OpenMode.ForWrite);
                restore.Locked = locked;
                throw new Fault("VIEWPORT_LOCK", "恢复视口显示锁后中止本次操作。");
            }
        }
    }

    private static void RestoreLock(Document doc, ObjectId id, bool locked)
    {
        const string command = "MVIEW";
        using var selection = Gssoft.Gscad.EditorInput.SelectionSet.FromObjectIds([id]);
        if (selection.Count != 1 || selection.GetObjectIds().Single() != id)
            throw new Fault("VIEWPORT_SELECTION", "未能单独选定目标视口。");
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
                doc.Editor.Command("_.MVIEW", "_Lock", locked ? "_On" : "_Off", selection, "");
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

    public void Check(Document doc, Transaction tx)
    {
        if (!original.Matches(doc)) throw new Fault("WRONG_DOCUMENT", "视口操作后原图不符。");
        var c = new DrawingContext(doc, tx, original.Envelope());
        CheckSheet(c);
        var after = Capture(c);
        var actual = after.Find(handle);
        string? field = Verification.Difference(expected, actual, 1e-7);
        if (field != null || Math.Abs(actual.Num("custom_scale") - scale) > scale * 1e-10 ||
            before.Topology != after.Topology || before.Other(handle) != after.Other(handle))
            throw new Fault("VERIFY_FAILED", $"视口回读与计划不符。{field ?? "比例、拓扑或非目标视口"}");
        if (ReferenceEquals(tx, original.Tx))
            proof = new Evidence(original.Envelope(), before.Digest, after.Digest, actual.Str("etag"));
        else
        {
            verified = proof?.After == after.Digest;
            if (!verified) throw new Fault("VERIFY_FAILED", "独立回读视口摘要不符。");
        }
    }

    public bool Restored(Document doc, Transaction tx) => original.Matches(doc) &&
        Capture(new DrawingContext(doc, tx, original.Envelope())).Digest == before.Digest;

    public JsonElement Receipt(string planId)
    {
        if (!verified || proof == null) throw Fault.Invalid("视口复核未完成。");
        var result = Summary();
        result["handles"] = new[] { handle };
        result["plan_id"] = planId;
        result["after_etag"] = proof.Tag;
        result["lock_restored"] = true;
        result["dbmod_after"] = Convert.ToInt32(App.GetSystemVariable("DBMOD"));
        result["committed"] = true;
        return Json.Export(result);
    }

    public IChangeProof DetachProof() => proof ?? throw Fault.Invalid("缺少视口复核记录。");
    private sealed record Evidence(Obj Binding, string Before, string After, string Tag) : IChangeProof
    {
        public bool Unchanged(Document doc, Transaction tx) => Capture(new DrawingContext(doc, tx, Binding)).Digest == After;
        public bool Restored(Document doc, Transaction tx) => Capture(new DrawingContext(doc, tx, Binding)).Digest == Before;
    }
}

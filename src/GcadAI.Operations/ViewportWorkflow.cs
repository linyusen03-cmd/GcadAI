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
    private readonly Point2d center;
    private readonly Point3d paperCenter;
    private readonly double scale;
    private readonly Obj? link;
    private const string LinkKey = "GCADAI_VIEWPORT_SHEET_V1";
    private static readonly string[] Fields = ["layout_handle", "viewport_handle", "title_handle", "code", "view_digest"];
    private Evidence? proof;
    private bool verified;
    public int AffectedCount => 1;
    internal bool WritesSheetLink => link != null;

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
    private static Obj Row(DrawingContext c, Viewport vp)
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
        if (!vp.ExtensionDictionary.IsNull)
        {
            var dictionary = c.Read<DBDictionary>(vp.ExtensionDictionary);
            if (dictionary.Contains(LinkKey))
            {
                var record = c.Read<Xrecord>(dictionary.GetAt(LinkKey));
                using var payload = record.Data;
                var values = payload?.AsArray();
                if (values == null || values.Length != Fields.Length ||
                    values.Any(v => v.TypeCode != (int)DxfCode.Text || v.Value is not string))
                    throw new Fault("SHEET_LINK_CONFLICT", "视口图号记录异常，未修改。");
                var stored = new Obj();
                for (int i = 0; i < values.Length; i++) stored[Fields[i]] = values[i].Value;
                row["sheet_link"] = stored;
            }
        }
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
            rows.Add(h, Row(c, vp));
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
            "topology_etag", "handle", "etag", "before", "set", "bind_sheet");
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
        if (p.Has("bind_sheet"))
        {
            var sheet = p.Map("bind_sheet");
            sheet.Only("title_handle", "code");
            string code = sheet.Str("code", null, 80);
            var title = original.Find(HandleValue(sheet.Str("title_handle"))) as DBText;
            if (title == null || title.GetType() != typeof(DBText) || title.HasFields || !title.Visible ||
                code != title.TextString || string.IsNullOrWhiteSpace(code) || code.Any(char.IsControl))
                throw new Fault("WRONG_SHEET", "图号文字不在本布局或原值不符。");
            var view = new Obj { ["center"] = paperCenter.ToArray(), ["view_center"] = center.ToArray(),
                ["custom_scale"] = scale };
            link = new Obj { ["layout_handle"] = before.Layout, ["viewport_handle"] = handle,
                ["title_handle"] = Hex(title.Handle), ["code"] = code, ["view_digest"] = view.Digest() };
            if (row.Has("sheet_link"))
            {
                var stored = row.Map("sheet_link");
                if (Fields.Take(4).Any(field => stored.Str(field) != link.Str(field)))
                    throw new Fault("SHEET_LINK_CONFLICT", "图号绑定与视口现有记录不符。");
            }
            expected["sheet_link"] = link;
        }
        else if (row.Has("sheet_link"))
            throw new Fault("SHEET_LINK_CONFLICT", "视口已关联图号，须核对原图号后再更新。");
        else if ((Convert.ToInt32(App.GetSystemVariable("DBMOD")) & 1) == 0)
            throw new Fault("VIEWPORT_NOT_PERSISTED", "浩辰不会单独标记视口视图的修改。请先确认是否绑定本布局图号，未修改视口。");
    }

    private Viewport Find(DrawingContext c) => c.Find(HandleValue(handle)) as Viewport
        ?? throw new Fault("NOT_FOUND", "视口已关闭或不属于此布局。");

    private Obj Summary()
    {
        var row = original.Envelope();
        row["method"] = "update_viewport";
        row["writes_sheet_link"] = link != null;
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
        }
        finally
        {
            if (vp.Locked != locked) vp.Locked = locked;
            if (vp.Locked != locked) throw new Fault("VIEWPORT_LOCK", "未恢复视口显示锁。");
        }
        if (link != null)
        {
            // Explicit per-viewport sheet identity. No named dictionary, new
            // drawing object or application registration is needed.
            if (vp.ExtensionDictionary.IsNull) vp.CreateExtensionDictionary();
            var dict = original.Read<DBDictionary>(vp.ExtensionDictionary);
            using var buffer = new ResultBuffer(Fields.Select(k =>
                new TypedValue((int)DxfCode.Text, link.Str(k))).ToArray());
            if (dict.Contains(LinkKey))
                ((Xrecord)original.Tx.GetObject(dict.GetAt(LinkKey), OpenMode.ForWrite)).Data = buffer;
            else
            {
                var x = new Xrecord();
                try
                {
                    x.Data = buffer;
                    ((DBDictionary)original.Tx.GetObject(dict.ObjectId, OpenMode.ForWrite)).SetAt(LinkKey, x);
                    original.Tx.AddNewlyCreatedDBObject(x, true);
                }
                finally { if (x.ObjectId.IsNull) x.Dispose(); }
            }
        }
        vp.UpdateDisplay();
        vp.DowngradeOpen();
    }

    public void Check(Document doc, Transaction tx)
    {
        if (!original.Matches(doc)) throw new Fault("WRONG_DOCUMENT", "视口操作后原图不符。");
        var after = Capture(new DrawingContext(doc, tx, original.Envelope()));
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

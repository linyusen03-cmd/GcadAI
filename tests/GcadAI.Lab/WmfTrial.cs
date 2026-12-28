using Gssoft.Gscad.ApplicationServices;
using Gssoft.Gscad.DatabaseServices;
using Gssoft.Gscad.EditorInput;
using Gssoft.Gscad.Geometry;
using Gssoft.Gscad.Runtime;
using App = Gssoft.Gscad.ApplicationServices.Core.Application;

namespace GcadAI.Lab;

// Dedicated synthetic fixture only. No request-provided path, command or input.
public sealed partial class Entry
{
    private const string WmfCallback = "GCADAILABWMF";
    private static Entry? pendingWmf;
    private bool wmfInside;
    private long wmfQueued;
    private Document? wmfOwner;
    private int wmfStage;
    private string? wmfFailure;
    private int wmfInitial, wmfDbmod;
    private ObjectId[] wmfIds = [];
    private readonly Dictionary<string, object> wmfReport = new();

    private void WmfGuard(Document doc)
    {
        string marker = Path.Combine(folder, "wmf.local");
        Plain(marker);
        using var process = System.Diagnostics.Process.GetCurrentProcess();
        string expected = FormattableString.Invariant($"{process.Id}:{process.StartTime.ToUniversalTime().Ticks}:WMF");
        Check(new FileInfo(marker).Length == expected.Length &&
            File.ReadAllText(marker, System.Text.Encoding.ASCII) == expected, "WMF_GRANT");
        var db = doc.Database;
        Check(thread == Environment.CurrentManagedThreadId && ReferenceEquals(wmfOwner, doc) &&
            ReferenceEquals(App.DocumentManager.MdiActiveDocument, doc) && App.DocumentManager.Count == 1 && doc.IsActive
            && Paths.Equals(doc.Name, fixtures["A"]) && Paths.Equals(db.Filename, doc.Name)
            && db.CurrentSpaceId == SymbolUtilityServices.GetBlockModelSpaceId(db) && db.TileMode &&
            db.Insunits == UnitsValue.Millimeters && !doc.IsReadOnly && db.TransactionManager.NumberOfActiveTransactions == 0
            && Sys("CMDACTIVE") is 0 or 1 && Sys("DBMOD") == wmfDbmod && (wmfDbmod & 1) == 1 &&
            Sys("PICKFIRST") == 1 && Selection(doc, out _).Length == 0 && Sys("FILEDIA") == wmfInitial,
            "WMF_SOURCE");
        Verify(doc.Name);
    }

    private static ObjectId[] WmfSample(Document doc)
    {
        using var view = doc.Editor.GetCurrentView();
        Check(!view.PerspectiveEnabled && view.ViewDirection.GetNormal().IsEqualTo(Vector3d.ZAxis) &&
            Math.Abs(view.ViewTwist) < 1e-9 && doc.Editor.CurrentUserCoordinateSystem.IsEqualTo(Matrix3d.Identity),
            "WMF_PLAN");
        double u = Math.Floor(Math.Min(view.Width / 180, view.Height / 100));
        Check(u >= 1, "WMF_VIEW");
        Point3d P(int x, int y) => new(Math.Round(view.Target.X + view.CenterPoint.X) + u * x,
            Math.Round(view.Target.Y + view.CenterPoint.Y) + u * y, 0);
        var db = doc.Database;
        using var tx = db.TransactionManager.StartTransaction();
        var model = (BlockTableRecord)tx.GetObject(db.CurrentSpaceId, OpenMode.ForRead);
        var items = model.Cast<ObjectId>().Where(id => !id.IsErased).Take(7)
            .Select(id => (Entity)tx.GetObject(id, OpenMode.ForRead)).ToArray();
        Check(items.Length == 6 && items.All(e => e.Layer == "0" && e.Visible && !e.IsAProxy && !e.HasFields),
            "WMF_SAMPLE");
        var arc = items.OfType<Arc>().Single();
        var text = items.OfType<DBText>().Single();
        var block = items.OfType<BlockReference>().Single();
        var lead = items.OfType<Leader>().Single();
        var line = items.OfType<Line>().Single();
        var circle = items.OfType<Circle>().Single();
        Check(arc.Center.IsEqualTo(P(-35, 0)) && arc.Radius == 10 * u && Math.Abs(arc.StartAngle) < 1e-8 &&
            Math.Abs(arc.EndAngle - Math.PI / 2) < 1e-8 && text.TextString == "材料表 M3" &&
            text.Position.IsEqualTo(P(-40, 20)) && text.Height == 4 * u && block.Name == "M3_VECTOR" &&
            block.Position.IsEqualTo(P(10, 0)) && !block.IsDynamicBlock && lead.NumVertices == 3 &&
            lead.VertexAt(0).IsEqualTo(P(20, -10)) && lead.VertexAt(1).IsEqualTo(P(30, 0)) &&
            lead.VertexAt(2).IsEqualTo(P(50, 0)) && line.StartPoint.IsEqualTo(P(-60, -30)) &&
            line.EndPoint.IsEqualTo(P(-56, -25)) && circle.Center.IsEqualTo(P(60, 30)) &&
            circle.Radius == u * 5, "WMF_GEOMETRY");
        var definition = (BlockTableRecord)tx.GetObject(block.BlockTableRecord, OpenMode.ForRead);
        var memberId = definition.Cast<ObjectId>().Single(id => !id.IsErased);
        var member = (Line)tx.GetObject(memberId, OpenMode.ForRead);
        Check(definition.Origin.IsEqualTo(P(-60, -30)) && member.StartPoint.IsEqualTo(P(-60, -30)) &&
            member.EndPoint.IsEqualTo(P(-56, -25)),
            "WMF_BLOCK");
        ObjectId[] ids = [arc.ObjectId, text.ObjectId, block.ObjectId, lead.ObjectId, line.ObjectId, circle.ObjectId];
        tx.Abort();
        return ids;
    }

    private object WmfTrial(Document doc, string action)
    {
        RequireA(doc, doc.Database);
        if (action == "wmfstatus")
            return new { stage = wmfStage, running = pendingWmf != null || wmfInside, error = wmfFailure,
                filedia = Sys("FILEDIA"), dbmod = Sys("DBMOD"), evidence = wmfReport };
        Check(!wmfInside && wmfFailure == null && pendingWmf == null && wmfWindowRequest == null &&
            wmfWindowStage == 0 && !wmfWindowFailed &&
            (wmfStage == 0 && action == "wmfselection" || wmfStage == 1 && action == "wmfmodel"), "WMF_STEP");
        if (wmfStage == 0)
        {
            wmfOwner = doc;
            wmfDbmod = Sys("DBMOD");
            wmfInitial = Sys("FILEDIA");
            Check(wmfInitial is 0 or 1, "WMF_INITIAL");
            WmfGuard(doc);
            wmfIds = WmfSample(doc);
        }
        WmfGuard(doc);
        wmfQueued = Environment.TickCount64;
        pendingWmf = this;
        try { doc.SendStringToExecute(WmfCallback + " ", false, false, false); }
        catch
        {
            pendingWmf = null;
            wmfFailure = "WMF_QUEUE";
            throw;
        }
        return new { requested = wmfStage + 1 };
    }

    [CommandMethod(WmfCallback, SourceFlags | CommandFlags.NoUndoMarker | CommandFlags.NoPaperSpace)]
    public static void WmfExecute()
    {
        var lab = pendingWmf;
        if (lab == null || lab.wmfInside) return;
        pendingWmf = null;
        lab.wmfInside = true;
        try
        {
            var doc = lab.wmfOwner!;
            Check(Environment.TickCount64 - lab.wmfQueued < 5000 &&
                string.Equals(doc.CommandInProgress, WmfCallback, StringComparison.OrdinalIgnoreCase), "WMF_EXPIRED");
            lab.WmfGuard(doc);
            Check(WmfSample(doc).SequenceEqual(lab.wmfIds), "WMF_IDS");
            lab.ExportWmfSample(doc);
            lab.wmfStage++;
        }
        catch (System.Exception ex) { lab.wmfFailure = DimFailure(ex); }
        finally { lab.wmfInside = false; }
    }

    private void ExportWmfSample(Document doc)
    {
        var ids = wmfStage == 0 ? wmfIds[..4] : wmfIds;
        var output = Path.Combine(Directory.GetParent(folder)!.FullName, wmfStage == 0 ? "O02-selection.wmf" : "O02-model.wmf");
        var pending = Path.Combine(folder, Guid.NewGuid().ToString("N") + ".wmf");
        RequireAbsent(output);
        RequireAbsent(pending);
        using var selected = SelectionSet.FromObjectIds(ids);
        Check(selected.Count == ids.Length && selected.GetObjectIds().ToHashSet().SetEquals(ids), "WMF_SELECTION");
        wmfReport.Clear();
        wmfReport["before"] = wmfInitial;
        wmfReport["pending"] = pending;
        wmfReport["handles"] = ids.Select(id => id.Handle.ToString()).ToArray();
        bool timedOut = false;
        long began = Environment.TickCount64;
        const int limit = 5000;
        void Restore()
        {
            Check(thread == Environment.CurrentManagedThreadId, "WMF_THREAD");
            if (wmfInitial == 1 && Sys("FILEDIA") == 0) App.SetSystemVariable("FILEDIA", (short)1);
            int actual = Sys("FILEDIA");
            wmfReport["after"] = actual;
            Check(actual == wmfInitial, "WMF_RESTORE");
        }
        // The host-thread timer can run during a nested message loop. Never
        // call the editor from a worker, or send delayed command text.
        using var timer = new System.Windows.Forms.Timer { Interval = limit };
        timer.Tick += (_, _) =>
        {
            timer.Stop();
            timedOut = true;
            try { Restore(); }
            catch (System.Exception ex) { wmfReport["timerError"] = DimFailure(ex); }
        };
        WmfGuard(doc);
        timer.Start();
        try
        {
            if (wmfInitial == 1) App.SetSystemVariable("FILEDIA", (short)0);
            int during = Sys("FILEDIA");
            wmfReport["during"] = during;
            Check(during == 0 && !timedOut && Environment.TickCount64 - began < limit, "WMF_NOT_READY");
            doc.Editor.Command("_.WMFOUT", pending, selected, "");
        }
        finally
        {
            timer.Stop();
            Restore();
            wmfReport["elapsedMs"] = Environment.TickCount64 - began;
        }
        Check(!timedOut && Environment.TickCount64 - began < limit, "WMF_TIMEOUT");
        WmfGuard(doc);
        Check(WmfSample(doc).SequenceEqual(wmfIds), "WMF_SOURCE_CHANGED");
        var sha256 = Digest(pending);
        RequireAbsent(output);
        File.Move(pending, output, overwrite: false);
        Check(Digest(output) == sha256, "WMF_DIGEST");
        wmfReport["sha256"] = sha256;
        wmfReport["output"] = output;
    }
}

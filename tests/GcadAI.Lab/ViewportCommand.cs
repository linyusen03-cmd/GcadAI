using Gssoft.Gscad.ApplicationServices;
using Gssoft.Gscad.DatabaseServices;
using Gssoft.Gscad.EditorInput;
using Gssoft.Gscad.Runtime;
using App = Gssoft.Gscad.ApplicationServices.Core.Application;

namespace GcadAI.Lab;

public sealed partial class Entry
{
    private const string ViewCommand = "GCADAILABVLOCK";
    private static Entry? activeViewTest;
    private Document? viewTestOwner;
    private readonly List<object> viewStages = [];
    private string? viewFailure;
    private long viewStart;

    private object TrialLock(Document doc, bool status)
    {
        var db = doc.Database;
        Check(Directory.GetParent(folder)!.Name.StartsWith("m3vlock", StringComparison.Ordinal) &&
            !doc.IsReadOnly && doc.IsActive && !db.TileMode && Sys("CVPORT") == 1 &&
            Paths.Equals(doc.Name, fixtures["C"]) && Paths.Equals(doc.Name, db.Filename), "LOCK_SCOPE");
        if (status)
            return new { running = activeViewTest != null, stages = viewStages, viewFailure, dbmod = Sys("DBMOD") };
        Check(viewTestOwner == null && activeViewTest == null && Sys("DBMOD") == 0, "LOCK_BUSY");
        viewTestOwner = doc;
        activeViewTest = this;
        viewStart = Environment.TickCount64;
        try { doc.SendStringToExecute(ViewCommand + " ", false, false, false); }
        catch { activeViewTest = null; throw; }
        return new { requested = true };
    }

    [CommandMethod(ViewCommand, SourceFlags)]
    public static void LockCommand()
    {
        var current = activeViewTest;
        if (current == null) return;
        activeViewTest = null;
        try { current.InspectLock(); }
        catch (System.Exception e) { current.viewFailure = DimFailure(e); }
    }

    private void InspectLock()
    {
        var doc = viewTestOwner!;
        var db = doc.Database;
        void Scope()
        {
            Check(ReferenceEquals(doc, App.DocumentManager.MdiActiveDocument) && doc.IsActive && !doc.IsReadOnly &&
                !db.TileMode && Sys("CVPORT") == 1 && Paths.Equals(doc.Name, fixtures["C"]) &&
                db.TransactionManager.NumberOfActiveTransactions == 0 && Paths.Equals(doc.Name, db.Filename) &&
                string.Equals(doc.CommandInProgress, ViewCommand, StringComparison.OrdinalIgnoreCase), "VIEW_CONTEXT");
        }
        ObjectId Review(string stage, bool locked)
        {
            Scope();
            using var tx = db.TransactionManager.StartTransaction();
            var space = (BlockTableRecord)tx.GetObject(db.CurrentSpaceId, OpenMode.ForRead);
            var entities = space.Cast<ObjectId>().Select(id => (Entity)tx.GetObject(id, OpenMode.ForRead)).ToList();
            var v = entities.OfType<Viewport>().Single(p => p.Number > 1);
            var id = v.ObjectId;
            viewStages.Add(new { stage, handle = id.Handle.ToString(), v.Locked, v.CustomScale,
                viewCenter = v.ViewCenter.ToArray(), dbmod = Sys("DBMOD") });
            Check(entities.Count == 7 && entities.OfType<DBText>().Single(s => s.TextString == "M3-01") != null &&
                v.Locked == locked && v.On && Math.Abs(v.CustomScale-.7) < 1e-10, "VIEW_MISMATCH");
            tx.Commit();
            return id;
        }
        Verify(fixtures["C"]);
        Check(Environment.TickCount64 - viewStart < 5000 && Sys("DBMOD") == 0 && Selection(doc, out _).Length == 0,
            "VIEW_CALLBACK");
        ObjectId target = Review("original", true);
        void Set(bool value)
        {
            Scope();
            using var selection = SelectionSet.FromObjectIds([target]);
            Check(selection.Count == 1 && selection.GetObjectIds().Single() == target, "UNSAFE_SELECTION");
            try { doc.Editor.Command("_.MVIEW", "_Lock", value ? "_On" : "_Off", selection, ""); }
            finally
            {
                if (doc.CommandInProgress.Equals("MVIEW", StringComparison.OrdinalIgnoreCase))
                    doc.Editor.Command();
            }
        }
        Set(false);
        try { Check(Review("unlocked", false) == target, "VIEW_CHANGED"); }
        finally { Set(true); }
        Check(Review("restored", true) == target, "VIEW_CHANGED");
    }
}

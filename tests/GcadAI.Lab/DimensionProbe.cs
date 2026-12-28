using Gssoft.Gscad.ApplicationServices;
using Gssoft.Gscad.DatabaseServices;
using Gssoft.Gscad.EditorInput;
using Gssoft.Gscad.Geometry;
using Gssoft.Gscad.Runtime;
using App = Gssoft.Gscad.ApplicationServices.Core.Application;

namespace GcadAI.Lab;

public sealed partial class Entry
{
    private const string DimCallback = "GCADAILABDIMSTEP";
    private static readonly string[] DimSequence = ["dimprobecreate", "dimprobebind", "dimprobenear",
        "dimprobeunbind", "dimprobenear", "dimprobebind", "dimprobenear", "dimprobestart", "dimprobeend"];
    private static Entry? queuedDim;
    private Document? dimOwner;
    private ObjectId[] dimIds = [];
    private readonly List<string> dimEvents = [];
    private Point3d dimCenter;
    private double dimUnit;
    private int dimStep;
    private long dimQueuedAt;
    private string? dimError;
    private string? dimNative;
    private bool dimInside;

    private object DimensionProbe(Document doc, string action)
    {
        RequireA(doc, doc.Database);
        if (action == "dimprobestatus")
        {
            Check(ReferenceEquals(doc, dimOwner), "DIM_OWNER");
            bool pending = queuedDim != null || dimInside;
            if (!pending && dimError == null)
            {
                try { DimCheck(doc); }
                catch (System.Exception ex) { dimError = DimFailure(ex); }
            }
            return new
            {
                stage = dimStep,
                running = pending,
                error = dimError,
                events = dimEvents.ToArray(),
                center = dimCenter.ToArray(),
                unit = dimUnit,
                handles = dimIds.Select(id => id.Handle.ToString()).ToArray(),
                state = Inspect(doc, null)
            };
        }
        Check(queuedDim == null && !dimInside && dimError == null && !invoking && expectedCommand == null
              && dimStep < DimSequence.Length && action == DimSequence[dimStep], "DIM_STEP");
        if (dimStep == 0)
        {
            Check(dimOwner == null, "DIM_USED");
            RequireBlankSource(doc);
            using var view = doc.Editor.GetCurrentView();
            Check(!view.PerspectiveEnabled && view.ViewDirection.GetNormal().IsEqualTo(Vector3d.ZAxis)
                  && Math.Abs(view.ViewTwist) < 1e-9, "DIM_NEED_PLAN");
            dimCenter = new Point3d(Math.Round(view.Target.X + view.CenterPoint.X),
                Math.Round(view.Target.Y + view.CenterPoint.Y), 0);
            dimUnit = Math.Floor(Math.Min(view.Width / 180, view.Height / 80) * 10) / 10;
            Check(dimUnit is >= 0.5 and <= 100, "DIM_VIEW_SIZE");
            dimOwner = doc;
        }
        DimCheck(doc);
        dimEvents.Clear();
        doc.CommandWillStart += DimStarting;
        queuedDim = this;
        dimQueuedAt = Environment.TickCount64;
        // Queue only the registered callback. No native input survives a stale request.
        try { doc.SendStringToExecute(DimCallback + " ", false, false, false); }
        catch
        {
            queuedDim = null;
            doc.CommandWillStart -= DimStarting;
            dimError = "DIM_QUEUE";
            throw;
        }
        return new { requested = dimStep + 1 };
    }

    private static string DimFailure(System.Exception ex) => ex switch
    {
        InvalidDataException e => e.Message,
        Gssoft.Gscad.Runtime.Exception e => e.ErrorStatus.ToString(),
        _ => ex.GetType().Name
    };

    private void DimStarting(object sender, CommandEventArgs args)
    {
        var name = args.GlobalCommandName;
        if (dimEvents.Count < 16) dimEvents.Add("start:" + name);
        if (!string.Equals(name, dimInside ? dimNative : DimCallback, StringComparison.OrdinalIgnoreCase))
            dimError ??= "DIM_UNEXPECTED_COMMAND";
    }

    [CommandMethod(DimCallback, SourceFlags | CommandFlags.NoPaperSpace)]
    public static void RunDimensionStep()
    {
        var lab = queuedDim;
        if (lab == null || lab.dimInside) return;
        queuedDim = null;
        var doc = lab.dimOwner!;
        lab.dimInside = true;
        try
        {
            Check(lab.dimError == null && Environment.TickCount64 - lab.dimQueuedAt < 5000
                  && string.Equals(doc.CommandInProgress, DimCallback, StringComparison.OrdinalIgnoreCase),
                  "DIM_STALE_CALLBACK");
            lab.DimCheck(doc);
            int next = lab.dimStep + 1;
            if (next is 2 or 4 or 6) lab.DimAssociate(doc, next);
            else lab.DimEdit(doc.Database, next);
            lab.dimStep = next;
        }
        catch (System.Exception ex) { lab.dimError ??= DimFailure(ex); }
        finally
        {
            doc.CommandWillStart -= lab.DimStarting;
            lab.dimInside = false;
        }
    }

    private Point3d DimPoint(double x, double y) => dimCenter + new Vector3d(x * dimUnit, y * dimUnit, 0);

    private void DimCheck(Document doc, bool repaired = false)
    {
        var db = doc.Database;
        Check(Environment.CurrentManagedThreadId == thread && ReferenceEquals(doc, dimOwner) && doc.IsActive
              && ReferenceEquals(doc, App.DocumentManager.MdiActiveDocument) && App.DocumentManager.Count == 1
              && Paths.Equals(doc.Name, fixtures["A"]) && Paths.Equals(db.Filename, doc.Name)
              && !doc.IsReadOnly && db.TileMode && db.CurrentSpaceId == SymbolUtilityServices.GetBlockModelSpaceId(db)
              && db.Insunits == UnitsValue.Millimeters && db.DimAssoc == 2 && Sys("CMDACTIVE") is 0 or 1
              && db.TransactionManager.NumberOfActiveTransactions == 0 && Sys("PICKFIRST") == 1
              && Selection(doc, out _).Length == 0 && doc.Editor.CurrentUserCoordinateSystem.IsEqualTo(Matrix3d.Identity)
              && (dimStep != 0 || Sys("DBMOD") == 0), "DIM_SCOPE");
        Verify(fixtures["A"]);
        using var tx = db.TransactionManager.StartTransaction();
        var layer = (LayerTableRecord)tx.GetObject(db.Clayer, OpenMode.ForRead);
        var model = (BlockTableRecord)tx.GetObject(db.CurrentSpaceId, OpenMode.ForRead);
        var ids = model.Cast<ObjectId>().Where(id => !id.IsErased).Take(4).ToArray();
        Check(layer.Name == "0" && !layer.IsLocked && !layer.IsOff && !layer.IsFrozen &&
              ids.Length == (dimStep == 0 ? 0 : 3) && ids.ToHashSet().SetEquals(dimIds), "DIM_OBJECTS");
        if (dimStep != 0)
        {
            var rows = dimIds.Select(id => (Entity)tx.GetObject(id, OpenMode.ForRead)).ToArray();
            Check(rows.All(row => row.LayerId == db.Clayer && row.Visible && row.OwnerId == model.ObjectId),
                  "DIM_CHANGED");
            var target = (Line)rows[0];
            var near = (Line)rows[1];
            var dim = (AlignedDimension)rows[2];
            static bool Same(Point3d a, Point3d b) => a.DistanceTo(b) <= 1e-7;
            Check(Same(target.StartPoint, DimPoint(dimStep >= 8 ? -60 : -50, -12))
                  && Same(target.EndPoint, DimPoint(dimStep >= 9 ? 70 : 50, -12))
                  && Same(near.StartPoint, DimPoint(dimStep >= 7 ? -55 : -50, 0))
                  && Same(near.EndPoint, DimPoint(dimStep >= 5 && !repairedOutsideLab ? 60 : dimStep >= 3 ? 55 : 50, 0)),
                  "DIM_LINES");
            var first = repaired || dimStep >= 6 ? target.StartPoint : DimPoint(-50, dimStep == 1 ? 8 : 0);
            var second = repaired || dimStep >= 6 ? target.EndPoint : DimPoint(dimStep >= 3 ? 55 : 50, dimStep == 1 ? 8 : 0);
            Check(Same(dim.XLine1Point, first) && Same(dim.XLine2Point, second)
                  && Math.Abs(dim.Measurement - first.DistanceTo(second)) <= 1e-7
                  && string.IsNullOrEmpty(dim.DimensionText), "DIM_FOLLOW");
        }
        tx.Abort();
    }

    private void DimEdit(Database db, int next)
    {
        using var tx = db.TransactionManager.StartTransaction();
        if (next == 1)
        {
            var model = (BlockTableRecord)tx.GetObject(db.CurrentSpaceId, OpenMode.ForWrite);
            ObjectId Add(Entity entity)
            {
                entity.SetDatabaseDefaults(db);
                var id = model.AppendEntity(entity);
                tx.AddNewlyCreatedDBObject(entity, true);
                return id;
            }
            using var target = new Line(DimPoint(-50, -12), DimPoint(50, -12));
            using var near = new Line(DimPoint(-50, 0), DimPoint(50, 0));
            using var dim = new AlignedDimension(DimPoint(-50, 8), DimPoint(50, 8), DimPoint(0, 24), "", db.Dimstyle);
            dimIds = [Add(target), Add(near), Add(dim)];
        }
        else
        {
            // No dimension write is permitted after creation. Movement is the test oracle.
            var line = (Line)tx.GetObject(dimIds[next < 8 ? 1 : 0], OpenMode.ForWrite);
            switch (next)
            {
                case 3: line.EndPoint = DimPoint(55, 0); break;
                case 5: line.EndPoint = DimPoint(60, 0); break;
                case 7: line.StartPoint = DimPoint(-55, 0); break;
                case 8: line.StartPoint = DimPoint(-60, -12); break;
                case 9: line.EndPoint = DimPoint(70, -12); break;
                default: throw new InvalidDataException("DIM_EDIT");
            }
        }
        Check(dimError == null, "DIM_INTERRUPTED");
        tx.Commit();
    }

    private void DimAssociate(Document doc, int next)
    {
        using var selection = SelectionSet.FromObjectIds([dimIds[2]]);
        Check(selection.Count == 1 && selection.GetObjectIds().Single() == dimIds[2], "DIM_SELECTION");
        var editor = doc.Editor;
        var start = DimPoint(-50, next == 2 ? 0 : -12);
        var end = DimPoint(50, next == 2 ? 0 : -12);
        if (next != 4)
        {
            // In a plan view these are the two closest competing extension origins.
            int number = Sys("CVPORT");
            int aperture = Sys("APERTURE");
            double pixels = Math.Abs(editor.PointToScreen(start, number).Y -
                editor.PointToScreen(DimPoint(-50, next == 2 ? 8 : 0), number).Y);
            Check(pixels > 2 * aperture && aperture > 0, "DIM_PICK_AMBIGUOUS");
            dimEvents.Add($"aperture={aperture},osnapcoord={Sys("OSNAPCOORD")},osmode={Sys("OSMODE")}");
        }
        dimNative = next == 4 ? "DIMDISASSOCIATE" : "DIMREASSOCIATE";
        void Failed(object sender, CommandEventArgs e)
        {
            dimEvents.Add("failed:" + e.GlobalCommandName);
            dimError ??= "DIM_COMMAND_FAILED";
        }
        void Cancelled(object sender, CommandEventArgs e)
        {
            dimEvents.Add("cancelled:" + e.GlobalCommandName);
            dimError ??= "DIM_COMMAND_CANCELLED";
        }
        void Ended(object sender, CommandEventArgs e) => dimEvents.Add("end:" + e.GlobalCommandName);
        doc.CommandFailed += Failed;
        doc.CommandCancelled += Cancelled;
        doc.CommandEnded += Ended;
        try
        {
            // A synchronous, complete command only. No pause token, arbitrary
            // command string, global change to snapping, or queued keystrokes.
            if (next == 4) editor.Command("_.DIMDISASSOCIATE", selection, "");
            else editor.Command("_.DIMREASSOCIATE", selection, "", "_END", start, "_END", end);
        }
        finally
        {
            try
            {
                if (ReferenceEquals(doc, App.DocumentManager.MdiActiveDocument) && doc.IsActive &&
                    string.Equals(doc.CommandInProgress, dimNative, StringComparison.OrdinalIgnoreCase))
                {
                    dimError ??= "DIM_INCOMPLETE";
                    editor.Command();
                }
            }
            finally
            {
                doc.CommandFailed -= Failed;
                doc.CommandCancelled -= Cancelled;
                doc.CommandEnded -= Ended;
                dimNative = null;
            }
        }
    }
}

using Gssoft.Gscad.ApplicationServices;
using Gssoft.Gscad.DatabaseServices;
using Gssoft.Gscad.Geometry;
using Gssoft.Gscad.Runtime;
using App = Gssoft.Gscad.ApplicationServices.Core.Application;

namespace GcadAI.Lab;

// Acts as an independent editor for the change-listener test. No product references
// or user command strings. The four steps are single-use and restricted to sole, new A.
public sealed partial class Entry
{
    private static Entry? executing;
    private Document? externalDoc;
    private int externalStage;
    private string? externalError;
    private string[] externalHandles = [];
    private readonly List<string> observedCommands = [];
    private bool invoking;
    private string? expectedCommand;
    private long scheduled;
    private const string Add = "GCADAILABADD", Edit = "GCADAILABEDIT", Undo = "GCADAILABUNDO", Redo = "GCADAILABREDO";
    private const CommandFlags SourceFlags = CommandFlags.Modal | CommandFlags.NoHistory | CommandFlags.NoBlockEditor;

    private object External(Document doc, string action)
    {
        if (action == "externalstatus")
            return new
            {
                stage = externalStage,
                running = expectedCommand != null && externalError == null,
                failed = externalError != null,
                error = externalError,
                handles = externalHandles,
                observedCommands
            };
        Check(externalError == null && !invoking && expectedCommand == null && executing == null, "EXTERNAL_STOPPED");
        int stage = action switch
        {
            "externaladd" => 1,
            "externaledit" => 2,
            "externalundo" => 3,
            "externalredo" => 4,
            _ => throw new InvalidDataException("EXTERNAL_STEP")
        };
        Check(stage == externalStage + 1, "EXTERNAL_ORDER");
        if (stage == 1)
        {
            Check(externalDoc == null && Sys("DBMOD") == 0, "FRESH_A_REQUIRED");
            externalDoc = doc;
            doc.CommandWillStart += UnexpectedCommand;
        }
        ExternalGuard(doc, stage - 1);
        scheduled = Environment.TickCount64;
        expectedCommand = stage switch { 1 => Add, 2 => Edit, 3 => Undo, _ => Redo };
        executing = this;
        // Only these registered callbacks can run. In particular U/REDO are never
        // queued as raw commands that could outlive a change of document.
        doc.SendStringToExecute(expectedCommand + " ", false, false, false);
        return new { requested = stage };
    }

    private void UnexpectedCommand(object sender, CommandEventArgs e)
    {
        if (observedCommands.Count < 20) observedCommands.Add(e.GlobalCommandName);
        if (!invoking && !string.Equals(e.GlobalCommandName, expectedCommand, StringComparison.OrdinalIgnoreCase))
            externalError = "INTERVENING_COMMAND";
    }

    [CommandMethod(Add, SourceFlags)]
    public static void LabAdd() => Invoke(Add);

    [CommandMethod(Edit, SourceFlags)]
    public static void LabEdit() => Invoke(Edit);

    [CommandMethod(Undo, SourceFlags | CommandFlags.NoUndoMarker)]
    public static void LabUndo() => Invoke(Undo);

    [CommandMethod(Redo, SourceFlags | CommandFlags.NoUndoMarker)]
    public static void LabRedo() => Invoke(Redo);

    private static void Invoke(string name)
    {
        var lab = executing;
        if (lab == null || lab.invoking || name != lab.expectedCommand) return;
        executing = null;
        lab.expectedCommand = null;
        var doc = lab.externalDoc!;
        try
        {
            Check(lab.externalError == null && Environment.TickCount64 - lab.scheduled < 5000 &&
                  string.Equals(doc.CommandInProgress, name, StringComparison.OrdinalIgnoreCase), "EXTERNAL_EXPIRED");
            lab.invoking = true;
            lab.ExternalGuard(doc, lab.externalStage);
            if (name == Undo) doc.Editor.Command("_.U");
            else if (name == Redo) doc.Editor.Command("_.REDO");
            else lab.EditSource(doc);
            lab.ExternalGuard(doc, lab.externalStage + 1);
            lab.externalStage++;
        }
        catch (System.Exception e) { lab.externalError ??= e.Message; }
        finally
        {
            lab.invoking = false;
            if (lab.externalStage == 4 || lab.externalError != null) doc.CommandWillStart -= lab.UnexpectedCommand;
        }
    }

    private void ExternalGuard(Document doc, int stage)
    {
        var db = doc.Database;
        if (!invoking) RequireA(doc, db);
        else
        {
            Check(doc.IsActive && ReferenceEquals(App.DocumentManager.MdiActiveDocument, doc) &&
                  Paths.Equals(doc.Name, fixtures["A"]) && Paths.Equals(db.Filename, doc.Name) &&
                  Sys("CMDACTIVE") is 0 or 1, "NOT_ORIGINAL_A");
            Verify(fixtures["A"]);
        }
        Check(Environment.CurrentManagedThreadId == thread && ReferenceEquals(doc, externalDoc) &&
              !doc.IsReadOnly && App.DocumentManager.Count == 1 && db.TileMode &&
              db.CurrentSpaceId == SymbolUtilityServices.GetBlockModelSpaceId(db) &&
              db.TransactionManager.NumberOfActiveTransactions == 0 && db.Insunits == UnitsValue.Millimeters &&
              Sys("PICKFIRST") == 1 && Selection(doc, out _).Length == 0 && (Sys("UNDOCTL") & 11) == 1,
              "EXTERNAL_STATE");
        if (stage == 0) Check(Sys("DBMOD") == 0, "FRESH_A_REQUIRED");
        using var tx = db.TransactionManager.StartTransaction();
        CheckExternalModel(db, tx, stage);
        tx.Commit();
    }

    private void CheckExternalModel(Database db, Transaction tx, int stage)
    {
        var layer = (LayerTableRecord)tx.GetObject(db.Clayer, OpenMode.ForRead);
        Check(layer.Name == "0" && !layer.IsLocked && !layer.IsOff && !layer.IsFrozen &&
              !layer.IsDependent && !layer.IsHidden, "LAYER_ZERO");
        var model = (BlockTableRecord)tx.GetObject(db.CurrentSpaceId, OpenMode.ForRead);
        var ids = model.Cast<ObjectId>().Where(id => !id.IsErased).Take(3).ToArray();
        Check(ids.Length == (stage == 0 ? 0 : 2), "EXTERNAL_COUNT");
        if (stage == 0) return;
        var line = (Line)tx.GetObject(ids[0], OpenMode.ForRead);
        var label = (DBText)tx.GetObject(ids[1], OpenMode.ForRead);
        bool moved = stage is 2 or 4;
        Check(externalHandles.SequenceEqual(ids.Select(id => id.Handle.ToString())) &&
              line.LayerId == db.Clayer && label.LayerId == db.Clayer &&
              line.StartPoint == new Point3d(100, moved ? 180 : 100, 0) &&
              line.EndPoint == new Point3d(900, moved ? 180 : 100, 0) &&
              label.Height == 30 && label.Position == new Point3d(100, 220, 0) &&
              label.TextString == (moved ? "M2-B" : "M2-A"), "EXTERNAL_GEOMETRY");
    }

    private void EditSource(Document doc)
    {
        var db = doc.Database;
        using var tx = db.TransactionManager.StartTransaction();
        CheckExternalModel(db, tx, externalStage);
        var model = (BlockTableRecord)tx.GetObject(db.CurrentSpaceId, OpenMode.ForRead);
        if (externalStage == 0)
        {
            tx.GetObject(model.ObjectId, OpenMode.ForWrite);
            using var line = new Line(new Point3d(100, 100, 0), new Point3d(900, 100, 0));
            using var text = new DBText();
            line.SetDatabaseDefaults(db);
            text.SetDatabaseDefaults(db);
            text.Position = new Point3d(100, 220, 0);
            text.Height = 30;
            text.TextString = "M2-A";
            model.AppendEntity(line);
            tx.AddNewlyCreatedDBObject(line, true);
            model.AppendEntity(text);
            tx.AddNewlyCreatedDBObject(text, true);
            externalHandles = [line.Handle.ToString(), text.Handle.ToString()];
        }
        else
        {
            var ids = model.Cast<ObjectId>().Where(id => !id.IsErased).ToArray();
            ((Line)tx.GetObject(ids[0], OpenMode.ForWrite)).TransformBy(Matrix3d.Displacement(new Vector3d(0, 80, 0)));
            ((DBText)tx.GetObject(ids[1], OpenMode.ForWrite)).TextString = "M2-B";
        }
        CheckExternalModel(db, tx, externalStage + 1);
        doc.TransactionManager.QueueForGraphicsFlush();
        tx.Commit();
    }
}

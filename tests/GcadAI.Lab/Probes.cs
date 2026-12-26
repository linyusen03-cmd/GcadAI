using Gssoft.Gscad.DatabaseServices;
using Gssoft.Gscad.EditorInput;
using Gssoft.Gscad.Geometry;
using App = Gssoft.Gscad.ApplicationServices.Core.Application;
using Document = Gssoft.Gscad.ApplicationServices.Document;
using DocumentLockMode = Gssoft.Gscad.ApplicationServices.DocumentLockMode;

namespace GcadAI.Lab;

public sealed partial class Entry
{
    private WeakReference<Document>? selectionOwner;
    private ObjectId[] ownedIds = [];

    private void RequireA(Document doc, Database db)
    {
        Check(ReferenceEquals(doc, App.DocumentManager.MdiActiveDocument) && doc.IsActive &&
              Paths.Equals(doc.Name, fixtures["A"]) && Paths.Equals(db.Filename, fixtures["A"]) &&
              db.BlockTableId == doc.Database.BlockTableId && db.LayerTableId == doc.Database.LayerTableId &&
              Sys("CMDACTIVE") == 0 && string.IsNullOrEmpty(doc.CommandInProgress) &&
              App.GetSystemVariable("CMDNAMES") is "", "STALE_A");
        Verify(fixtures["A"]);
    }

    private static ObjectId[] Selection(Document doc, out PromptStatus status)
    {
        var result = doc.Editor.SelectImplied();
        status = result.Status;
        // The raw status is retained in the evidence. Do not treat cancelled or
        // interrupted input, an inaccessible editor or a non-null selection as empty.
        if (status is (PromptStatus.None or PromptStatus.Error) && result.Value == null) return [];
        Check(status == PromptStatus.OK && result.Value != null, "SELECTION_UNKNOWN");
        using var set = result.Value!;
        Check(set.Count <= 16, "SELECTION_LIMIT");
        var ids = set.GetObjectIds();
        Check(ids.Length == set.Count && ids.Distinct().Count() == ids.Length &&
              ids.All(id => !id.IsNull && id.IsValid && !id.IsErased), "SELECTION_INVALID");
        return ids;
    }

    private static ObjectId[] Pair(Database db)
    {
        using var tx = db.TransactionManager.StartTransaction();
        var model = (BlockTableRecord)tx.GetObject(SymbolUtilityServices.GetBlockModelSpaceId(db), OpenMode.ForRead);
        var ids = model.Cast<ObjectId>().Where(id => !id.IsErased).Take(3).ToArray();
        Check(ids.Length == 2, "PAIR_COUNT");
        Type? first = null;
        foreach (ObjectId id in ids)
        {
            var e = (Entity)tx.GetObject(id, OpenMode.ForRead);
            var kind = e.GetType();
            first ??= kind;
            Check((kind == typeof(Line) || kind == typeof(Polyline)) && first == kind && e.Layer == "0"
                  && e.OwnerId == model.ObjectId && e.Visible && !e.IsAProxy, "PAIR_TYPE");
        }
        tx.Abort();
        return ids;
    }

    private object RunProbe(Document doc, string action)
    {
        var db = doc.Database;
        RequireA(doc, db);
        Check(db.TransactionManager.NumberOfActiveTransactions == 0, "TRANSACTION");
        if (action == "abort") return AbortLines(doc, db);
        if (action != "inspectselection")
        {
            Check(!doc.IsReadOnly && db.TileMode && db.CurrentSpaceId == SymbolUtilityServices.GetBlockModelSpaceId(db)
                  && Sys("PICKFIRST") == 1, "PICKFIRST_DISABLED");
            ObjectId[] pair = Pair(db);
            RequireA(doc, db);
            ObjectId[] previous = Selection(doc, out _);
            if (action == "pickfirst")
            {
                Check(previous.Length == 0, "NONEMPTY_SELECTION");
                doc.Editor.SetImpliedSelection(pair);
                selectionOwner = new(doc);
                ownedIds = pair;
            }
            else
            {
                Check(action == "clearfirst" && selectionOwner != null && selectionOwner.TryGetTarget(out var owner)
                      && ReferenceEquals(owner, doc) && ownedIds.Length == 2 &&
                      ownedIds.ToHashSet().SetEquals(pair) && ownedIds.ToHashSet().SetEquals(previous),
                      "NOT_OUR_SELECTION");
                doc.Editor.SetImpliedSelection(Array.Empty<ObjectId>());
            }
        }
        var selected = Selection(doc, out var status);
        if (action == "pickfirst")
            Check(ownedIds.ToHashSet().SetEquals(selected), "PICKFIRST_NOT_CONFIRMED");
        if (action == "clearfirst")
        {
            Check(selected.Length == 0, "CLEAR_NOT_CONFIRMED");
            selectionOwner = null;
            ownedIds = [];
        }
        using var view = doc.Editor.GetCurrentView();
        var snapshot = new
        {
            path = doc.Name,
            dbmod = Sys("DBMOD"),
            pickfirst = Sys("PICKFIRST"),
            selectionStatus = status.ToString(),
            count = selected.Length,
            handles = selected.Select(id => id.Handle.ToString()).Order(StringComparer.Ordinal).ToArray(),
            layout = (string)App.GetSystemVariable("CTAB"),
            currentLayer = (string)App.GetSystemVariable("CLAYER"),
            view = new
            {
                center = view.CenterPoint.ToArray(),
                target = view.Target.ToArray(),
                direction = view.ViewDirection.ToArray(),
                width = view.Width,
                height = view.Height,
                twist = view.ViewTwist,
                perspective = view.PerspectiveEnabled
            }
        };
        RequireA(doc, db);
        return snapshot;
    }

    private object AbortLines(Document doc, Database db)
    {
        Check(!doc.IsReadOnly && db.TileMode && db.Insunits == UnitsValue.Millimeters &&
              db.CurrentSpaceId == SymbolUtilityServices.GetBlockModelSpaceId(db), "MODEL_ONLY");
        int before = Sys("DBMOD");
        Check(before == 0 && db.TransactionManager.NumberOfActiveTransactions == 0 &&
              Sys("PICKFIRST") == 1 && Selection(doc, out _).Length == 0, "NEED_CLEAN_EMPTY_A");
        var modelId = SymbolUtilityServices.GetBlockModelSpaceId(db);
        var handles = new List<string>();
        using (doc.LockDocument())
        {
            RequireA(doc, db);
            Check(doc.LockMode(true) is DocumentLockMode.Write or DocumentLockMode.ExclusiveWrite or
                  DocumentLockMode.AutoWrite or DocumentLockMode.ProtectedAutoWrite, "NO_WRITE_LOCK");
            Check(Sys("DBMOD") == 0 && db.TransactionManager.NumberOfActiveTransactions == 0 &&
                  Sys("PICKFIRST") == 1 && Selection(doc, out _).Length == 0, "NEED_CLEAN_EMPTY_A");
            using var tx = db.TransactionManager.StartTransaction();
            try
            {
                var model = (BlockTableRecord)tx.GetObject(modelId, OpenMode.ForRead);
                Check(!model.Cast<ObjectId>().Any(id => !id.IsErased), "NONEMPTY_A");
                var layer = (LayerTableRecord)tx.GetObject(db.Clayer, OpenMode.ForRead);
                Check(layer.Name == "0" && !layer.IsLocked && !layer.IsOff && !layer.IsFrozen &&
                      !layer.IsDependent && !layer.IsHidden, "NEED_LAYER_ZERO");
                tx.GetObject(modelId, OpenMode.ForWrite);
                foreach (int y in new[] { 100, 200 })
                {
                    using var line = new Line(new Point3d(100, y, 0), new Point3d(500, y, 0));
                    line.SetDatabaseDefaults(db);
                    line.LayerId = layer.ObjectId;
                    model.AppendEntity(line);
                    tx.AddNewlyCreatedDBObject(line, true);
                    handles.Add(line.Handle.ToString());
                }
                Check(model.Cast<ObjectId>().Count(id => !id.IsErased) == 2 &&
                      handles.Distinct().Count() == 2, "INSERT_NOT_CONFIRMED");
            }
            finally { tx.Abort(); }
        }
        RequireA(doc, db);
        Check(db.TransactionManager.NumberOfActiveTransactions == 0, "ROLLBACK_UNKNOWN");
        using (var read = db.TransactionManager.StartTransaction())
        {
            var model = (BlockTableRecord)read.GetObject(modelId, OpenMode.ForRead);
            Check(!model.Cast<ObjectId>().Any(id => !id.IsErased), "ROLLBACK_RESIDUE");
            read.Abort();
        }
        Check(Selection(doc, out _).Length == 0, "SELECTION_CHANGED");
        return new
        {
            path = doc.Name,
            dbmodBefore = before,
            dbmodAfter = Sys("DBMOD"),
            countBefore = 0,
            transientHandles = handles,
            aborted = true,
            committed = false,
            countAfter = 0
        };
    }
}

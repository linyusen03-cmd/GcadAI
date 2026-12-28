using Gssoft.Gscad.ApplicationServices;
using Gssoft.Gscad.DatabaseServices;
using Gssoft.Gscad.Geometry;

namespace GcadAI.Lab;

public sealed partial class Entry
{
    // Fixed diagnostic for the two-frame C sample. Every probe is rolled
    // back. The only document object addressed is its locked paper viewport.
    private object TrialViewportSignals(Document doc)
    {
        var db = doc.Database;
        var path = fixtures["C"];
        Check(Directory.GetParent(folder)!.Name.StartsWith("m3signal", StringComparison.Ordinal) &&
            doc.IsActive && !db.TileMode && !doc.IsReadOnly && Sys("CVPORT") == 1 &&
            Sys("CMDACTIVE") == 0 && Sys("DBMOD") == 0 &&
            db.TransactionManager.NumberOfActiveTransactions == 0 &&
            Paths.Equals(doc.Name, path) && Paths.Equals(db.Filename, path), "VIEW_SIGNAL_SCOPE");
        Verify(path);
        var info = new List<object>();
        string handle;
        using (doc.LockDocument())
        using (var tx = db.TransactionManager.StartTransaction())
        {
            var space = (BlockTableRecord)tx.GetObject(db.CurrentSpaceId, OpenMode.ForRead);
            var pages = ViewportPages(db, tx).OrderBy(l => l.TabOrder).ToList();
            Check(pages.Count == 2 && pages[0].BlockTableRecordId == space.ObjectId, "NOT_FIRST_PAGE");
            var objects = space.Cast<ObjectId>().Select(id => (Entity)tx.GetObject(id, OpenMode.ForRead)).ToList();
            Check(objects.Count == 7 && objects.OfType<DBText>().Count(t => t.TextString == "M3-01") == 1,
                "WRONG_SHEET");
            var v = objects.OfType<Viewport>().Single(p => p.Number > 1);
            handle = v.Handle.ToString();
            Check(v.Locked && v.On && v.ViewCenter == new Point2d(210, 148.5) &&
                Math.Abs(v.CustomScale - .7) < 1e-10 && v.CenterPoint == new Point3d(210,155.5,0),
                "NOT_FIXED_VIEWPORT");
            void Step(string name, Action? action = null)
            {
                string? error = null;
                try { action?.Invoke(); }
                catch (Gssoft.Gscad.Runtime.Exception e) { error = e.ErrorStatus.ToString(); }
                info.Add(new { name, error, dirty = Sys("DBMOD"), v.IsModified, v.IsModifiedGraphics });
            }
            Step("initial");
            v = (Viewport)tx.GetObject(v.ObjectId, OpenMode.ForWrite);
            Step("open");
            Step("unlock", () => v.Locked = false);
            Step("center", () => v.ViewCenter = new Point2d(220, 145));
            Step("scale", () => v.CustomScale = .8);
            Step("graphics", () => v.RecordGraphicsModified(true));
            Step("relock", () => v.Locked = true);
            Step("display", () => v.UpdateDisplay());
            Step("translate", () => v.TransformBy(Matrix3d.Displacement(Vector3d.XAxis)));
            Step("undo_enabled", () => v.DisableUndoRecording(false));
            Step("anchor", () => v.CenterPoint = new Point3d(210, 155.5, 0));
            Step("queue", () => doc.TransactionManager.QueueForGraphicsFlush());
            Step("flush", () => doc.TransactionManager.FlushGraphics());
            Step("regen", () => doc.Editor.Regen());
            Step("extension", () => { if (v.ExtensionDictionary.IsNull) v.CreateExtensionDictionary(); });
            const string trialCode = "GCADAI_VIEWPORT_SHEET_V1";
            Step("named", () =>
            {
                var names = (DBDictionary)tx.GetObject(db.NamedObjectsDictionaryId, OpenMode.ForWrite);
                Check(!names.Contains(trialCode), "EXISTING_METADATA");
                using var payload = new ResultBuffer(new TypedValue((int)DxfCode.Text, "M3-01"));
                using var record = new Xrecord { Data = payload };
                names.SetAt(trialCode, record);
                tx.AddNewlyCreatedDBObject(record, true);
            });
            Step("app", () =>
            {
                var apps = (RegAppTable)tx.GetObject(db.RegAppTableId, OpenMode.ForWrite);
                Check(!apps.Has(trialCode), "EXISTING_REGAPP");
                using var entry = new RegAppTableRecord { Name = trialCode };
                apps.Add(entry);
                tx.AddNewlyCreatedDBObject(entry, true);
            });
            Step("xdata", () =>
            {
                using var values = new ResultBuffer(new TypedValue((int)DxfCode.ExtendedDataRegAppName, trialCode),
                    new TypedValue((int)DxfCode.ExtendedDataAsciiString, "M3-01"));
                v.XData = values;
            });
            Step("close", () => v.DowngradeOpen());
            tx.Abort();
        }
        using (var check = db.TransactionManager.StartTransaction())
        {
            var space = (BlockTableRecord)check.GetObject(db.CurrentSpaceId, OpenMode.ForRead);
            var id = space.Cast<ObjectId>().Single(x => x.Handle.ToString() == handle);
            var v = (Viewport)check.GetObject(id, OpenMode.ForRead);
            Check(v.Locked && v.On && v.ViewCenter == new Point2d(210,148.5) &&
                Math.Abs(v.CustomScale - .7) < 1e-10 && v.CenterPoint == new Point3d(210,155.5,0),
                "VIEW_NOT_RESTORED");
            const string name = "GCADAI_VIEWPORT_SHEET_V1";
            Check(!((RegAppTable)check.GetObject(db.RegAppTableId, OpenMode.ForRead)).Has(name) &&
                  !((DBDictionary)check.GetObject(db.NamedObjectsDictionaryId, OpenMode.ForRead)).Contains(name) &&
                  v.GetXDataForApplication(name) == null, "VIEW_PROBE_MUST_ROLL_BACK");
            check.Commit();
        }
        Verify(path);
        return new { handle, info, afterAbort = Sys("DBMOD") };
    }
}

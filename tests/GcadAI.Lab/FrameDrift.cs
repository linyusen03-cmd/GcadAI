using Gssoft.Gscad.ApplicationServices;
using Gssoft.Gscad.DatabaseServices;
using Gssoft.Gscad.Geometry;

namespace GcadAI.Lab;

public sealed partial class Entry
{
    // This Lab runs outside the parameter service and deliberately does not
    // update its group metadata. It simulates a separate editor changing p1.
    private object ChangeColumn(Document doc)
    {
        var db = doc.Database;
        RequireA(doc, db);
        Check(db.TileMode && db.UndoRecording && (Sys("DBMOD") & 1) != 0, "FRAME_STATE");
        string handle;
        using (doc.LockDocument())
        {
            RequireA(doc, db);
            _ = FrameDigest(db);
            using var tx = db.TransactionManager.StartTransaction();
            var space = (BlockTableRecord)tx.GetObject(db.CurrentSpaceId, OpenMode.ForRead);
            var left = space.Cast<ObjectId>().Where(id => !id.IsErased)
                .Select(id => tx.GetObject(id, OpenMode.ForRead)).OfType<Line>().Single(l =>
                l.StartPoint == Point3d.Origin && l.EndPoint == new Point3d(0, 2000, 0));
            Check(!left.ExtensionDictionary.IsNull && !((LayerTableRecord)tx.GetObject(left.LayerId,
                OpenMode.ForRead)).IsLocked, "FRAME_NOT_MARKED");
            handle = left.Handle.ToString();
            ((Line)tx.GetObject(left.ObjectId, OpenMode.ForWrite)).EndPoint = new Point3d(0, 2050, 0);
            tx.Commit();
        }
        RequireA(doc, db);
        return new { handle, state = Inspect(doc, null) };
    }
}

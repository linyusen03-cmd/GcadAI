using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Gssoft.Gscad.ApplicationServices;
using Gssoft.Gscad.DatabaseServices;
using Gssoft.Gscad.Geometry;
using Gssoft.Gscad.Runtime;
using App = Gssoft.Gscad.ApplicationServices.Core.Application;

namespace GcadAI.Lab;

public sealed partial class Entry
{
    private const string MoreCallback = "GCADAILABDIMMORE";
    private static Entry? queuedMore;
    private Document? moreG;
    private Handle[] moreHandles = [];
    private string? moreControl, moreDisk, moreError;
    private long moreQueued;
    private int moreStep;
    private bool moreInside;

    private void MoreGrant()
    {
        CheckGrant();
        var marker = Path.Combine(folder, "dim-more.local");
        Plain(marker);
        using var process = System.Diagnostics.Process.GetCurrentProcess();
        string value = FormattableString.Invariant($"{process.Id}:{process.StartTime.ToUniversalTime().Ticks}:D05");
        Check(fixtures.ContainsKey("G") && exportedFrame == null && new FileInfo(marker).Length == value.Length &&
            File.ReadAllText(marker, Encoding.ASCII) == value, "D05_GRANT");
    }

    private static string MoreDigest(object data) =>
        Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(data)));

    private sealed record MoreRecord(string Handle, string Type, string Layer, string? Style, double[] Start,
        double[] End, double[]? DimLine, double[]? Text, double Measurement, string? Link, string[] Reactors);

    // Resolve handles afresh in the database under inspection. Never reuse A's
    // ObjectIds to read or write G. The fourth dimension is never selected.
    private MoreRecord[] MoreRead(Database db)
    {
        Check(db.TileMode && db.Insunits == UnitsValue.Millimeters && db.DimAssoc == 2 &&
            db.CurrentSpaceId == SymbolUtilityServices.GetBlockModelSpaceId(db) &&
            db.TransactionManager.NumberOfActiveTransactions == 0 && moreHandles.Length == 4, "D05_DATABASE");
        using var tx = db.TransactionManager.StartTransaction();
        var owner = (BlockTableRecord)tx.GetObject(db.CurrentSpaceId, OpenMode.ForRead);
        var ids = owner.Cast<ObjectId>().Where(id => !id.IsErased).Take(5).ToArray();
        Check(ids.Length == 4 && ids.Select(i => i.Handle.Value).ToHashSet().SetEquals(moreHandles.Select(h => h.Value)),
            "D05_OBJECT_SET");
        var layer = (LayerTableRecord)tx.GetObject(db.Clayer, OpenMode.ForRead);
        Check(layer.Name == "0" && !layer.IsFrozen && !layer.IsLocked && !layer.IsOff, "D05_LAYER");
        static double[] P(Point3d p) => p.ToArray().Select(v => Math.Round(v, 7)).ToArray();
        var rows = new List<MoreRecord>();
        foreach (var handle in moreHandles)
        {
            var id = ids.Single(i => i.Handle.Value == handle.Value);
            var e = (Entity)tx.GetObject(id, OpenMode.ForRead);
            using var data = e.XData;
            Check(e.OwnerId == owner.ObjectId && e.LayerId == db.Clayer && e.Visible && !e.HasFields &&
                !e.IsAProxy && data == null && (rows.Count < 2 ? e is Line : e is AlignedDimension), "D05_ENTITY");
            using var links = e.GetPersistentReactorIds();
            var linked = links?.Cast<ObjectId>().ToArray() ?? [];
            Check(linked.Length <= 1 && linked.All(i => !i.IsErased && i.ObjectClass.Name == "AcDbDimAssoc" &&
                i.ObjectClass.DxfName == "DIMASSOC"), "D05_REACTOR");
            var reactors = linked.Select(i => i.Handle.ToString()).ToArray();
            if (e is Line line)
            {
                Check(line.ExtensionDictionary.IsNull && line.Thickness == 0, "D05_LINE");
                rows.Add(new(handle.ToString(), "Line", e.Layer, null, P(line.StartPoint), P(line.EndPoint),
                    null, null, Math.Round(line.Length, 7), null, reactors));
                continue;
            }
            var dim = (AlignedDimension)e;
            Check(string.IsNullOrEmpty(dim.DimensionText) && dim.Dimlfac == 1 && dim.DimensionStyle == db.Dimstyle,
                "D05_DIMENSION");
            string? link = null;
            if (rows.Count == 2)
            {
                Check(!dim.ExtensionDictionary.IsNull, "D05_NO_LINK");
                var dict = (DBDictionary)tx.GetObject(dim.ExtensionDictionary, OpenMode.ForRead);
                Check(dict.Count == 1 && dict.Contains("ACAD_DIMASSOC") &&
                    linked.SequenceEqual([dict.GetAt("ACAD_DIMASSOC")]), "D05_DICTIONARY");
                link = reactors.Single();
            }
            else Check(dim.ExtensionDictionary.IsNull && reactors.Length == 0 &&
                dim.XLine1Point.DistanceTo(DimPoint(-20, -28)) < 1e-7 &&
                dim.XLine2Point.DistanceTo(DimPoint(20, -28)) < 1e-7, "D05_CONTROL");
            rows.Add(new(handle.ToString(), "AlignedDimension", e.Layer, dim.DimensionStyleName,
                P(dim.XLine1Point), P(dim.XLine2Point), P(dim.DimLinePoint), P(dim.TextPosition),
                Math.Round(dim.Measurement, 7), link, reactors));
        }
        tx.Abort();
        Check(moreControl == null || moreControl == MoreDigest(rows[3]), "D05_CONTROL_CHANGED");
        return rows.ToArray();
    }

    private void MoreGeometry(MoreRecord[] rows, bool repaired, int stage)
    {
        var target = rows[0];
        var near = rows[1];
        var dim = rows[2];
        var linked = repaired ? target : near;
        var free = repaired ? near : target;
        static bool Same(double[] actual, Point3d expected) => new Point3d(actual).DistanceTo(expected) < 1e-7;
        Check(Same(target.Start, DimPoint(stage >= 2 ? -60 : -50, -12)) &&
            Same(target.End, DimPoint(stage >= 3 ? 70 : 50, -12)) &&
            Same(near.Start, DimPoint(stage >= 1 ? -55 : -50, 0)) && Same(near.End, DimPoint(55, 0)),
            "D05_LINE_GEOMETRY");
        Check(dim.Link != null && linked.Reactors.SequenceEqual([dim.Link]) && free.Reactors.Length == 0 &&
            dim.Start.SequenceEqual(linked.Start) && dim.End.SequenceEqual(linked.End) &&
            Math.Abs(dim.Measurement - linked.Measurement) < 1e-7, "D05_NOT_FOLLOWING");
    }

    private object AddControl(Document doc)
    {
        MoreGrant();
        RequireA(doc, doc.Database);
        Check(ReferenceEquals(doc, dimOwner) && dimStep == 3 && dimError == null && queuedDim == null &&
            !dimInside && moreHandles.Length == 0 && !hashes.ContainsKey(fixtures["G"]), "D05_INITIAL");
        RequireAbsent(fixtures["G"]);
        using (doc.LockDocument())
        {
            DimCheck(doc);
            var db = doc.Database;
            using var tx = db.TransactionManager.StartTransaction();
            var owner = (BlockTableRecord)tx.GetObject(db.CurrentSpaceId, OpenMode.ForWrite);
            using var control = new AlignedDimension(DimPoint(-20, -28), DimPoint(20, -28),
                DimPoint(0, -35), "", db.Dimstyle);
            control.SetDatabaseDefaults(db);
            owner.AppendEntity(control);
            tx.AddNewlyCreatedDBObject(control, true);
            moreHandles = [.. dimIds.Select(id => id.Handle), control.Handle];
            tx.Commit();
        }
        RequireA(doc, doc.Database);
        var rows = MoreRead(doc.Database);
        MoreGeometry(rows, false, 0);
        moreControl = MoreDigest(rows[3]);
        return new { rows, control = moreControl };
    }

    private object RegisterMore(Document doc)
    {
        MoreGrant();
        RequireA(doc, doc.Database);
        string path = fixtures["G"];
        Check(ReferenceEquals(doc, dimOwner) && moreControl != null && moreDisk == null &&
            moreG == null && !hashes.ContainsKey(path), "D05_REGISTRATION");
        var rows = MoreRead(doc.Database);
        MoreGeometry(rows, true, 0);
        string stamp = MoreDigest(rows);
        string sha = ExportDigest(path);
        Check(Digest(path) == sha && sha != FixtureHash, "D05_FILE");
        using (var disk = new Database(false, true))
        {
            disk.ReadDwgFile(path, FileOpenMode.OpenForReadAndAllShare, false, "");
            disk.CloseInput(true);
            Check(disk.BlockTableId != doc.Database.BlockTableId && Paths.Equals(disk.Filename, path) &&
                MoreDigest(MoreRead(disk)) == stamp, "D05_DISK_MISMATCH");
        }
        RequireA(doc, doc.Database);
        Check(Digest(path) == sha && ExportDigest(path) == sha && MoreDigest(MoreRead(doc.Database)) == stamp,
            "D05_CHANGED");
        moreDisk = stamp;
        hashes.Add(path, sha);
        return new { path, sha256 = sha, stamp, rows };
    }

    private void GuardMoreG(Document doc)
    {
        MoreGrant();
        Check(Environment.CurrentManagedThreadId == thread && ReferenceEquals(doc, moreG) && doc.IsActive &&
            ReferenceEquals(doc, App.DocumentManager.MdiActiveDocument) && App.DocumentManager.Count == 2 &&
            App.DocumentManager.Cast<Document>().Any(d => ReferenceEquals(d, dimOwner) &&
                Paths.Equals(d.Name, fixtures["A"]) && Paths.Equals(d.Database.Filename, fixtures["A"])) &&
            !doc.IsReadOnly && Paths.Equals(doc.Name, fixtures["G"]) && Paths.Equals(doc.Database.Filename, doc.Name)
            && Sys("CMDACTIVE") is 0 or 1 && Sys("PICKFIRST") == 1 && Selection(doc, out _).Length == 0
            && doc.Editor.CurrentUserCoordinateSystem.IsEqualTo(Matrix3d.Identity), "D05_COPY_ONLY");
        Verify(fixtures["A"]);
        Verify(fixtures["G"]);
    }

    private object MoreGAction(Document doc, string action)
    {
        Check(moreDisk != null && moreControl != null && !moreInside, "D05_NO_COPY");
        if (action == "dimattach")
        {
            Check(moreG == null && Sys("DBMOD") == 0 && !doc.IsReadOnly &&
                MoreDigest(MoreRead(doc.Database)) == moreDisk, "D05_REOPEN");
            moreG = doc;
        }
        GuardMoreG(doc);
        if (action is "dimattach" or "dimcheck")
        {
            var rows = MoreRead(doc.Database);
            if (moreError == null && queuedMore == null) MoreGeometry(rows, true, moreStep);
            return new { stage = moreStep, running = queuedMore != null, error = moreError, rows,
                control = MoreDigest(rows[3]), dbmod = Sys("DBMOD") };
        }
        Check(queuedMore == null && moreError == null && moreStep < 3 &&
            action == new[] { "dimcopynear", "dimcopystart", "dimcopyend" }[moreStep], "D05_MOVE_STAGE");
        MoreGeometry(MoreRead(doc.Database), true, moreStep);
        queuedMore = this;
        moreQueued = Environment.TickCount64;
        try { doc.SendStringToExecute(MoreCallback + " ", false, false, false); }
        catch { queuedMore = null; moreError = "D05_QUEUE"; throw; }
        return new { requested = moreStep + 1 };
    }

    [CommandMethod(MoreCallback, SourceFlags | CommandFlags.NoPaperSpace)]
    public static void MoveMore()
    {
        var lab = queuedMore;
        if (lab == null || lab.moreInside) return;
        queuedMore = null;
        lab.moreInside = true;
        try
        {
            var doc = lab.moreG!;
            Check(lab.moreError == null && Environment.TickCount64 - lab.moreQueued < 5000 &&
                string.Equals(doc.CommandInProgress, MoreCallback, StringComparison.OrdinalIgnoreCase), "D05_CALLBACK");
            lab.GuardMoreG(doc);
            var db = doc.Database;
            lab.MoreGeometry(lab.MoreRead(db), true, lab.moreStep);
            using var tx = db.TransactionManager.StartTransaction();
            Check(db.TryGetObjectId(lab.moreHandles[lab.moreStep == 0 ? 1 : 0], out ObjectId id), "D05_HANDLE");
            var line = (Line)tx.GetObject(id, OpenMode.ForWrite);
            Check(line.OwnerId == db.CurrentSpaceId && line.Layer == "0", "D05_LINE_OWNER");
            switch (lab.moreStep)
            {
                case 0: line.StartPoint = lab.DimPoint(-55, 0); break;
                case 1: line.StartPoint = lab.DimPoint(-60, -12); break;
                case 2: line.EndPoint = lab.DimPoint(70, -12); break;
                default: throw new InvalidDataException("D05_STAGE");
            }
            tx.Commit();
            lab.moreStep++;
        }
        catch (System.Exception error) { lab.moreError = DimFailure(error); }
        finally { lab.moreInside = false; }
    }
}

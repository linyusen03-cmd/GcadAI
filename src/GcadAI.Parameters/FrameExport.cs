#if GCADAI_LAB_IO
using System.Security.Cryptography;
using System.Text;
using GcadAI.Operations;
using Gssoft.Gscad.ApplicationServices;
using Gssoft.Gscad.DatabaseServices;
using Gssoft.Gscad.Geometry;
using App = Gssoft.Gscad.ApplicationServices.Core.Application;

namespace GcadAI.Parameters;

// Lab-only D -> G. No drawing command, active database SaveAs, metadata repair or overwrite.
internal static class FrameExport
{
    private const string Rack = "rack-01";
    private static readonly StringComparer Paths = StringComparer.OrdinalIgnoreCase;

    private static void Require(bool condition, string code, string detail)
    {
        if (!condition) throw new Fault(code, detail);
    }

    private static void Plain(string path)
    {
        for (string? item = path; item != null; item = Path.GetDirectoryName(item))
            Require((File.GetAttributes(item) & FileAttributes.ReparsePoint) == 0,
                "BAD_OUTPUT", "Reparse points are not permitted in Lab paths.");
    }

    private static string ValidatePaths(string source, string destination)
    {
        Require(Path.IsPathFullyQualified(source) && Path.IsPathFullyQualified(destination) &&
            Paths.Equals(Path.GetFullPath(source), source) && Paths.Equals(Path.GetFullPath(destination), destination)
            && Path.GetFileName(source) == "同名测试.dwg" && Path.GetFileName(destination) == "同名测试.dwg",
            "WRONG_DOCUMENT", "Expected canonical Lab drawing paths.");
        var d = new FileInfo(source);
        var g = new FileInfo(destination);
        var run = d.Directory?.Parent;
        Require(d.Exists && d.Directory?.Name == "D" && g.Directory?.Name == "G" && g.Directory.Exists &&
            run != null && run.Parent?.Name == "m2" && run.Parent.Parent?.Name == "sandbox" &&
            Paths.Equals(run.FullName, g.Directory.Parent?.FullName),
            "BAD_OUTPUT", "Only the authorized D and G pair from the same Lab run is allowed.");
        Plain(source);
        Plain(g.Directory!.FullName);
        Require(!Path.Exists(destination) && !Path.Exists(destination + ".sha256"),
            "OUTPUT_EXISTS", "The drawing or its checksum already exists.");
        return g.Directory.FullName;
    }

    private static string FileDigest(string path)
    {
        Plain(path);
        using var file = File.Open(path, FileMode.Open, FileAccess.Read, FileShare.Read);
        Require(file.Length is > 6 and < 4194304, "FRAME_SIZE", "Unexpected exported Lab drawing size.");
        return Convert.ToHexString(SHA256.HashData(file));
    }

    private static int Dbmod() => Convert.ToInt32(App.GetSystemVariable("DBMOD"));

    private static void Idle(Database db) =>
        Require(db.TransactionManager.NumberOfActiveTransactions == 0,
            "ACTIVE_TRANSACTION", "An open transaction prevents a verified copy.");

    private static void Independent(Database db, Database source)
    {
        Require(!ReferenceEquals(db, source) && db.BlockTableId != source.BlockTableId &&
            db.LayerTableId != source.LayerTableId && db.NamedObjectsDictionaryId != source.NamedObjectsDictionaryId,
            "WRONG_DATABASE", "A distinct side database is required.");
    }

    private static string[] ReadFrame(Database db, Document? sourceDocument, string etag)
    {
        Idle(db);
        Require(db.Insunits == UnitsValue.Millimeters && db.TileMode,
            "FRAME_DATABASE", "Expected a millimeter model drawing.");
        using var tx = db.TransactionManager.StartTransaction();
        var c = sourceDocument == null ? new DrawingContext(db, tx) :
            new DrawingContext(sourceDocument, tx, new Obj { ["document_id"] = "source", ["space"] = "Model" });
        Require(c.Owner.ObjectId == SymbolUtilityServices.GetBlockModelSpaceId(db) &&
            c.Db.NamedObjectsDictionaryId == db.NamedObjectsDictionaryId,
            "WRONG_DATABASE", "The model space or group dictionary belongs to a different database.");

        // This reopens the NOD record, scans all local markers, checks member
        // identities and geometry fingerprints, and replaces snapshots with actual data.
        var group = GroupStore.Read(c, Rack);
        Require(group.Digest() == etag, "STALE_GROUP", "Stored group or live geometry differs.");
        var parameters = group.Map("parameters");
        var required = new Dictionary<string, double>
        {
            ["span"] = 5000, ["left_height"] = 2000, ["right_height"] = 3000,
            ["offset"] = 500, ["x"] = 0, ["y"] = 0, ["z"] = 0
        };
        Require(parameters.Count == required.Count && required.All(item =>
            parameters.Map(item.Key).Str("unit") == "mm" && parameters.Map(item.Key).Num("value") == item.Value),
            "FRAME_PARAMETERS", "Unexpected rack parameters.");
        var links = group.Objects("relations", 4, 4).Select(r =>
            (r.Str("from"), r.Str("to"), r.Str("kind"))).ToHashSet();
        Require(links.SetEquals([("p1", "b1", "supports"), ("p2", "b1", "supports"),
            ("p1", "d1", "dimensioned_by"), ("p2", "d1", "dimensioned_by")]),
            "FRAME_RELATIONS", "Rack relationships differ.");

        var members = group.Objects("members", 4, 4).ToDictionary(m => m.Str("id"), StringComparer.Ordinal);
        var ids = c.Owner.Cast<ObjectId>().Where(id => !id.IsNull && !id.IsErased).ToArray();
        Require(ids.Length == 4 && ids.Select(id => DrawingContext.Hex(id.Handle)).ToHashSet()
            .SetEquals(members.Values.Select(m => m.Str("handle"))),
            "FRAME_MEMBERS", "Require exactly the four approved model-space handles.");
        Entity Member(string key, string role)
        {
            Require(members.ContainsKey(key) && members[key].Str("role") == role,
                "FRAME_MEMBERS", "Missing rack identity or role: " + key);
            var entity = c.Find(DrawingContext.HandleValue(members[key].Str("handle")))
                ?? throw new Fault("GROUP_MISSING", "Missing model-space member.");
            Require(entity.Visible && entity.Layer == "0" && !entity.HasFields && !entity.IsAProxy,
                "FRAME_MEMBERS", "Non-fixture member: " + key);
            return entity;
        }
        var a = Point3d.Origin;
        var b = new Point3d(5000, 0, 0);
        var left = new Point3d(0, 2000, 0);
        var right = new Point3d(5000, 3000, 0);
        void CheckLine(string key, string role, Point3d start, Point3d end) =>
            Require(Member(key, role) is Line line && line.StartPoint.Equals(start) && line.EndPoint.Equals(end)
                && line.Thickness == 0, "FRAME_GEOMETRY", "Line does not match the fixture: " + key);
        CheckLine("p1", "左柱", a, left);
        CheckLine("p2", "右柱", b, right);
        CheckLine("b1", "斜梁", left, right);
        Require(Member("d1", "柱距标注") is AlignedDimension dim && dim.XLine1Point.Equals(a) && dim.XLine2Point.Equals(b)
            && Math.Abs(dim.Measurement - 5000) <= 1e-6 && Math.Abs(dim.DimLinePoint.Y + 500) <= 1e-6
            && Math.Abs(dim.DimLinePoint.Z) <= 1e-6 && dim.DimensionStyleName == "ISO-25"
            && dim.DimensionText is null or "" or "<>" && Math.Abs(dim.Dimlfac - 1) <= 1e-12,
            "FRAME_DIMENSION", "Native rack dimension differs.");
        return members.OrderBy(p => p.Key, StringComparer.Ordinal).Select(p => p.Value.Str("handle")).ToArray();
    }

    internal static object NewCopy(Document doc, string source, string destination, string groupId, string groupEtag,
        Action confirmBeforeExport, Action beginExport)
    {
        Require(groupId == Rack && groupEtag is { Length: 64 }, "STALE_GROUP", "A fresh rack-01 digest is required.");
        confirmBeforeExport();
        string directory = ValidatePaths(source, destination);
        var db = doc.Database;
        int dbmod = Dbmod();
        void CheckSource()
        {
            Require(ReferenceEquals(doc, App.DocumentManager.MdiActiveDocument) && doc.IsActive &&
                Paths.Equals(doc.Name, source) && Paths.Equals(doc.Database.Filename, source) &&
                doc.Database.BlockTableId == db.BlockTableId && doc.Database.LayerTableId == db.LayerTableId &&
                Dbmod() == dbmod, "SOURCE_CHANGED", "Source document, path, database identity or DBMOD changed.");
            Idle(db);
        }
        CheckSource();
        var handles = ReadFrame(db, doc, groupEtag);
        CheckSource();
        void RecheckSource()
        {
            CheckSource();
            Require(ReadFrame(db, doc, groupEtag).SequenceEqual(handles), "SOURCE_CHANGED", "Source handles changed.");
            CheckSource();
        }
        var staging = Path.Combine(directory, Guid.NewGuid().ToString("N"));
        string temp = Path.Combine(staging, "frame.dwg");
        bool published = false;
        try
        {
            confirmBeforeExport();
            CheckSource();
            var copy = db.Wblock();
            Independent(copy, db);
            using (copy)
            {
                Require(ReadFrame(copy, null, groupEtag).SequenceEqual(handles),
                    "FRAME_COPY", "Full Wblock did not preserve the rack.");
                Idle(copy);
                RecheckSource();
                confirmBeforeExport();
                ValidatePaths(source, destination);
                Require(!Path.Exists(staging), "OUTPUT_EXISTS", "Staging path is occupied.");
                beginExport();
                Directory.CreateDirectory(staging);
                Plain(staging);
                Require(!Path.Exists(temp), "OUTPUT_EXISTS", "Temporary drawing is occupied.");
                CheckSource();
                copy.SaveAs(temp, DwgVersion.AC1032);
                Idle(copy);
            }
            RecheckSource();
            string digest = FileDigest(temp);
            using (var check = new Database(false, true))
            {
                check.ReadDwgFile(temp, FileOpenMode.OpenForReadAndReadShare, false, "");
                check.CloseInput(true);
                Independent(check, db);
                Require(Paths.Equals(check.Filename, temp) && ReadFrame(check, null, groupEtag).SequenceEqual(handles),
                    "FRAME_READBACK", "Reopened temporary file or model handles differ.");
                Idle(check);
            }
            confirmBeforeExport();
            RecheckSource();
            ValidatePaths(source, destination);
            Require(FileDigest(temp) == digest, "FRAME_CHANGED", "Temporary file changed during verification.");
            File.Move(temp, destination, overwrite: false);
            published = true;
            Require(FileDigest(destination) == digest, "FRAME_CHANGED", "Export digest mismatch.");
            using (var hashFile = File.Open(destination + ".sha256", FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                hashFile.Write(Encoding.ASCII.GetBytes(digest));
                hashFile.Flush(true);
            }
            Plain(destination + ".sha256");
            Require(FileDigest(destination) == digest && File.ReadAllBytes(destination + ".sha256")
                .SequenceEqual(Encoding.ASCII.GetBytes(digest)), "FRAME_CHANGED", "Final files differ.");
            RecheckSource();
            return new
            {
                source, destination, path = destination, sha256 = digest, groupId, groupEtag,
                count = handles.Length, handles, dbmodBefore = dbmod, dbmodAfter = Dbmod(),
                verified = true, exported = true, sourceSaved = false
            };
        }
        catch (Exception error)
        {
            // No cleanup or retry. The two final files cannot be published atomically as a pair.
            var details = new Obj { ["temporary"] = temp, ["destination"] = destination, ["published"] = published };
            try { RecheckSource(); details["source_verified"] = true; }
            catch (Exception) { details["source_verified"] = false; }
            if (error is Fault f && !published)
            {
                foreach (var item in details) f.Details[item.Key] = item.Value;
                throw;
            }
            if (published) throw new Fault("EXPORT_INCOMPLETE", "Destination exists. Preserve files and reconcile.", details);
            throw;
        }
    }
}
#endif

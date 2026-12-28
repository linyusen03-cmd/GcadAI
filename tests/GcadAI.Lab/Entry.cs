using System.Diagnostics;
using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Gssoft.Gscad.ApplicationServices;
using Gssoft.Gscad.DatabaseServices;
using Gssoft.Gscad.Geometry;
using App = Gssoft.Gscad.ApplicationServices.Core.Application;

[assembly: Gssoft.Gscad.Runtime.ExtensionApplication(typeof(GcadAI.Lab.Entry))]

namespace GcadAI.Lab;

public sealed partial class Entry : Gssoft.Gscad.Runtime.IExtensionApplication
{
    private const string FixtureHash = "7B84A7298D7798465015FD8AEDC5214A056B885D93C7FA2F748FBDAA5706FF54";
    private static readonly StringComparer Paths = StringComparer.OrdinalIgnoreCase;
    private record Settings(int pid, long startTicks, string token, Dictionary<string, string> drawings);
    private string folder = "";
    private byte[] key = [];
    private readonly Dictionary<string, string> fixtures = new();
    private readonly Dictionary<string, string> hashes = new(Paths);
    private string? reopenGrant;
    private string? exportedFrame;
    private readonly int thread = Environment.CurrentManagedThreadId;
    private long nextPoll;
    private int sequence = 1;
    private bool running;
    private (Document Doc, string Digest, long At)? reviewed;

    public void Initialize()
    {
        try
        {
            var assembly = typeof(Entry).Assembly;
            var root = assembly.GetCustomAttributes<AssemblyMetadataAttribute>().Single(a => a.Key == "ProjectRoot").Value!;
            var run = new FileInfo(assembly.Location).Directory!.Parent!;
            folder = Path.Combine(root, "sandbox", "m2", run.Name, "lab");
            Check(Regex.IsMatch(run.Name, @"\A[a-zA-Z0-9_-]{1,64}\z") &&
                  Paths.Equals(assembly.Location, Path.Combine(folder, "GcadAI.Lab.dll")), "LOCATION");
            Plain(assembly.Location);
            string config = Path.Combine(folder, "lab.json");
            Plain(config);
            Check(new FileInfo(config).Length <= 4096, "CONFIG_SIZE");
            var options = new JsonSerializerOptions { UnmappedMemberHandling = System.Text.Json.Serialization.JsonUnmappedMemberHandling.Disallow };
            var cfg = JsonSerializer.Deserialize<Settings>(File.ReadAllText(config), options)!;
            using var proc = Process.GetCurrentProcess();
            Check(cfg.pid == proc.Id && cfg.startTicks == proc.StartTime.ToUniversalTime().Ticks, "PROCESS");
            Check(Paths.Equals(Environment.ProcessPath, @"C:\浩辰CAD\浩辰CAD 2026\gcad.exe") &&
                  FileVersionInfo.GetVersionInfo(Environment.ProcessPath!).FileVersion == "26.2.0.1226", "HOST");
            key = Convert.FromHexString(cfg.token);
            Check(key.Length == 32 && key.Distinct().Count() >= 16, "TOKEN");
            Check(cfg.drawings.Count is >= 1 and <= 8, "LIST");
            if (cfg.drawings.TryGetValue("G", out var destination))
            {
                Check(destination == "G/同名测试.dwg" && cfg.drawings.GetValueOrDefault("D") == "D/同名测试.dwg",
                      "REOPEN_PATH");
                reopenGrant = FormattableString.Invariant($"{cfg.pid}:{cfg.startTicks}:G");
                CheckGrant();
            }
            foreach (var (alias, relative) in cfg.drawings)
            {
                Check(Regex.IsMatch(alias, @"\A[A-Z]\z") &&
                      Regex.IsMatch(relative, @"\A" + alias + @"/[\p{L}\p{N}_-]{1,64}\.dwg\z"), "PATH");
                var path = Path.GetFullPath(relative, run.FullName);
                Plain(Path.GetDirectoryName(path)!);
                if (alias is "B" or "C" or "E" or "F" or "G") RequireAbsent(path);
                else
                {
                    hashes.Add(path, FixtureHash);
                    Verify(path);
                }
                fixtures.Add(alias, path);
            }
            Check(fixtures.ContainsKey("A"), "NO_A");
            WriteNew("ready.json", new { cfg.pid, cfg.startTicks });
            App.Idle += Idle;
        }
        catch (Exception) { /* Fail closed, no external diagnostics or CAD commands. */ }
    }

    public void Terminate()
    {
        if (wmfWindowRequest != null) FailWmfWindow("terminate");
        App.Idle -= Idle;
    }

    private static void Check(bool valid, string reason)
    {
        if (!valid) throw new InvalidDataException(reason);
    }

    private static void Plain(string path)
    {
        for (string? p = path; p != null; p = Path.GetDirectoryName(p))
            Check(!File.GetAttributes(p).HasFlag(FileAttributes.ReparsePoint), "REPARSE");
    }

    private static string Digest(string path)
    {
        Plain(path);
        using var file = File.Open(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        Check(file.Length is > 6 and < 4194304, "FIXTURE_SIZE");
        return Convert.ToHexString(SHA256.HashData(file));
    }

    private void Verify(string path)
    {
        Check(hashes.TryGetValue(path, out var hash) && Digest(path) == hash, "FIXTURE");
        if (Paths.Equals(path, fixtures.GetValueOrDefault("G")))
        {
            CheckGrant();
            if (moreDisk != null) MoreGrant();
            Check((moreDisk != null || exportedFrame != null) && hash == ExportDigest(path), "REOPEN_MISMATCH");
        }
    }

    private void CheckGrant()
    {
        string grant = Path.Combine(folder, "export.local");
        Plain(grant);
        Check(reopenGrant != null && new FileInfo(grant).Length == reopenGrant.Length &&
              File.ReadAllText(grant, Encoding.ASCII) == reopenGrant, "REOPEN_GRANT");
    }

    private static string ExportDigest(string path)
    {
        string sidecar = path + ".sha256";
        Plain(sidecar);
        Check(new FileInfo(sidecar).Length == 64, "REOPEN_DIGEST");
        string sha256 = File.ReadAllText(sidecar, Encoding.ASCII);
        Check(Regex.IsMatch(sha256, @"\A[0-9A-F]{64}\z"), "REOPEN_DIGEST");
        return sha256;
    }

    private object RegisterExport(string path)
    {
        CheckGrant();
        Check(exportedFrame == null && !hashes.ContainsKey(path), "ALREADY_REGISTERED");
        string sha256 = ExportDigest(path);
        Check(Digest(path) == sha256, "REOPEN_MISMATCH");
        string baseline;
        using (var db = new Database(false, true))
        {
            db.ReadDwgFile(path, FileOpenMode.OpenForReadAndReadShare, false, "");
            db.CloseInput(true);
            baseline = FrameDigest(db);
        }
        Check(Digest(path) == sha256 && ExportDigest(path) == sha256, "REOPEN_MISMATCH");
        hashes.Add(path, sha256);
        exportedFrame = baseline;
        return new { path, sha256, count = 4, frameDigest = baseline };
    }

    // The export is never written here. Compare the four resident handles and their
    // geometry with the independently read disk baseline before allowing a clean close.
    private static string FrameDigest(Database db)
    {
        Check(db.TransactionManager.NumberOfActiveTransactions == 0 && db.Insunits == UnitsValue.Millimeters,
              "FRAME_DATABASE");
        var left = Point3d.Origin;
        var right = new Point3d(5000, 0, 0);
        var leftTop = new Point3d(0, 2000, 0);
        var rightTop = new Point3d(5000, 3000, 0);
        var expected = new HashSet<(Point3d, Point3d)> { (left, leftTop), (right, rightTop), (leftTop, rightTop) };
        var records = new SortedDictionary<string, object>(StringComparer.Ordinal);
        bool dimension = false;
        using var tx = db.TransactionManager.StartTransaction();
        var model = (BlockTableRecord)tx.GetObject(SymbolUtilityServices.GetBlockModelSpaceId(db), OpenMode.ForRead);
        foreach (ObjectId id in model)
        {
            if (id.IsErased) continue;
            var item = (Entity)tx.GetObject(id, OpenMode.ForRead);
            Check(records.Count < 4 && item.Layer == "0" && item.Visible, "FRAME_MEMBER");
            object shape;
            if (item is Line line)
            {
                Check(expected.Remove((line.StartPoint, line.EndPoint)), "FRAME_LINE");
                shape = new
                {
                    a = line.StartPoint.ToArray(),
                    b = line.EndPoint.ToArray(),
                    normal = line.Normal.ToArray(),
                    line.Thickness
                };
            }
            else if (item is AlignedDimension d)
            {
                Check(!dimension && d.XLine1Point.Equals(left) && d.XLine2Point.Equals(right) &&
                      Math.Abs(d.Measurement - 5000) <= 1e-6 && Math.Abs(d.DimLinePoint.Y + 500) <= 1e-6 &&
                      Math.Abs(d.DimLinePoint.Z) <= 1e-6 && d.DimensionStyleName == "ISO-25" &&
                      d.DimensionText is null or "" or "<>", "FRAME_DIMENSION");
                dimension = true;
                shape = new
                {
                    a = d.XLine1Point.ToArray(),
                    b = d.XLine2Point.ToArray(),
                    point = d.DimLinePoint.ToArray(),
                    d.Measurement,
                    d.Dimscale,
                    d.DimensionStyleName,
                    d.DimensionText
                };
            }
            else throw new InvalidDataException("FRAME_TYPE");
            records.Add(item.Handle.ToString(), new { item.Layer, item.ColorIndex, item.Linetype, item.LineWeight, shape });
        }
        Check(expected.Count == 0 && dimension && records.Count == 4, "FRAME_INCOMPLETE");
        tx.Commit();
        return Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(records)));
    }

    private static void RequireAbsent(string path)
    {
        Plain(Path.GetDirectoryName(path)!);
        Check(!Path.Exists(path) && !Path.Exists(path + ".sha256"), "EXISTS");
    }

    private static (string layer, Point3d start, Point3d end) Marker(string alias)
    {
        Check(alias is "B" or "C", "FIXTURE_TARGET");
        int x = alias == "B" ? 2000 : 3000;
        return ("M2_" + alias, new Point3d(x, 0, 0), new Point3d(x, 500, 0));
    }

    // The sole write transaction belongs to a fresh side database, never a document.
    private object CreateFixture(string alias, string path, Document? source = null, bool alternate = false,
        bool emptyGeometry = false, bool tables = false)
    {
        Check(alias is "B" or "C" or "E" or "F", "FIXTURE_TARGET");
        Check(!alternate || source != null, "NEED_A");
        Check(!emptyGeometry || (alternate && alias == "B"), "BOUNDS_TARGET");
        Check(!tables || (alternate && alias == "C" && !emptyGeometry), "TABLE_TARGET");
        int originalMod = 0;
        string? paperSelection = null;
        if (source != null)
        {
            Check(alternate ? alias is "B" or "C" : alias == "E", "FIXTURE_TARGET");
            RequireA(source, source.Database);
            originalMod = Sys("DBMOD");
            if (alternate) RequireBlankSource(source);
        }
        void CheckSource()
        {
            if (source == null) return;
            RequireA(source, source.Database);
            Check(Sys("DBMOD") == originalMod, "SOURCE_CHANGED");
        }
        RequireAbsent(path);
        Check(!hashes.ContainsKey(path), "ALREADY_CREATED");
        var template = fixtures["A"];
        Verify(template);
        Plain(folder);
        var staging = Path.Combine(folder, Guid.NewGuid().ToString("N"));
        Check(!Path.Exists(staging), "STAGING");
        Directory.CreateDirectory(staging);
        Plain(staging);
        string temp = Path.Combine(staging, "marker.dwg");
        using (var db = new Database(false, true))
        {
            db.ReadDwgFile(template, FileOpenMode.OpenForReadAndAllShare, false, "");
            db.CloseInput(true);
            if (source != null)
            {
                CheckSource();
                var live = source.Database;
                Check(db.BlockTableId != live.BlockTableId && db.LayerTableId != live.LayerTableId &&
                      db.DimStyleTableId != live.DimStyleTableId && db.Insunits == UnitsValue.Millimeters,
                      "UNSAFE_SIDE_DATABASE");
                if (alternate)
                    Check(db.TextStyleTableId != live.TextStyleTableId && db.LayoutDictionaryId != live.LayoutDictionaryId
                          && db.TileMode, "UNSAFE_SIDE_DATABASE");
            }
            using (var tr = db.TransactionManager.StartTransaction())
            {
                var model = (BlockTableRecord)tr.GetObject(SymbolUtilityServices.GetBlockModelSpaceId(db), OpenMode.ForWrite);
                foreach (ObjectId id in model) Check(id.IsErased, "TEMPLATE_NOT_EMPTY");
                if (tables) TablePair(db, tr, model);
                else if (alias == "E") BuildBlocks(db, tr, model);
                else if (alias == "F") BuildGrid(db, tr, model);
                else
                {
                    var marker = Marker(alias);
                    var layers = (LayerTable)tr.GetObject(db.LayerTableId, OpenMode.ForWrite);
                    using var layer = new LayerTableRecord { Name = marker.layer };
                    var layerId = layers.Add(layer);
                    tr.AddNewlyCreatedDBObject(layer, true);
                    using var line = new Line(marker.start, marker.end);
                    line.SetDatabaseDefaults(db);
                    line.LayerId = layerId;
                    model.AppendEntity(line);
                    tr.AddNewlyCreatedDBObject(line, true);
                }
                if (source != null)
                {
                    if (!alternate) AddLeafDimension(db, tr);
                    else if (emptyGeometry)
                    {
                        // A genuine empty definition and an empty label have no visible
                        // content. Never force an exception on a live business object.
                        var blocks = (BlockTable)tr.GetObject(db.BlockTableId, OpenMode.ForWrite);
                        using var empty = new BlockTableRecord { Name = "M2_EMPTY" };
                        var id = blocks.Add(empty);
                        tr.AddNewlyCreatedDBObject(empty, true);
                        using var insert = new BlockReference(new Point3d(500, 500, 0), id);
                        insert.SetDatabaseDefaults(db);
                        model.AppendEntity(insert);
                        tr.AddNewlyCreatedDBObject(insert, true);
                        using var label = new DBText();
                        label.SetDatabaseDefaults(db);
                        label.Position = new Point3d(800, 500, 0);
                        label.TextString = "";
                        label.Height = 20;
                        model.AppendEntity(label);
                        tr.AddNewlyCreatedDBObject(label, true);
                    }
                    else if (alias == "B") AddStandards(db, tr, model);
                    else if (!tables) db.Insunits = UnitsValue.Undefined;
                    CheckSource();
                }
                tr.Commit();
            }
            if (tables)
            {
                db.TileMode = false;
                Check(db.CurrentSpaceId == SymbolUtilityServices.GetBlockPaperSpaceId(db), "PAPER_SELECTION");
            }
            else if (alternate && alias == "C") paperSelection = SelectExistingPaper(db);
            CheckSource();
            RequireAbsent(temp);
            db.SaveAs(temp, DwgVersion.AC1032);
        }
        CheckSource();
        if (alternate) RequireBlankSource(source!);
        var sha256 = Digest(temp);
        RequireAbsent(path);
        File.Move(temp, path, overwrite: false);
        Check(Digest(path) == sha256, "CHANGED");
        using (var f = File.Open(path + ".sha256", FileMode.CreateNew, FileAccess.Write, FileShare.None))
            f.Write(Encoding.ASCII.GetBytes(sha256));
        hashes.Add(path, sha256);
        if (tables) return new { path, sha256, alias, expectedTables = 2 };
        if (emptyGeometry) return new { path, sha256, alias, expectedCount = 3 };
        if (alternate)
        {
            specialized.Add(alias);
            return new
            {
                path,
                sha256,
                alias,
                expectedCount = alias == "B" ? 7 : 1,
                expectedInsunits = alias == "B" ? 4 : 0,
                paperSelection
            };
        }
        if (source != null)
        {
            annotatedE = true;
            return new { path, sha256, alias, expectedCount = 1002, expectedMembers = 3 };
        }
        if (alias is "E" or "F")
            return new { path, sha256, alias, expectedCount = alias == "E" ? 1002 : 10000 };
        var (name, start, end) = Marker(alias);
        return new { path, sha256, layer = name, start = start.ToArray(), end = end.ToArray() };
    }

    private void WriteNew(string name, object value)
    {
        Plain(folder);
        using var file = File.Open(Path.Combine(folder, name), FileMode.CreateNew, FileAccess.Write, FileShare.None);
        JsonSerializer.Serialize(file, value);
    }

    private void Idle(object? sender, EventArgs args)
    {
        if (running || thread != Environment.CurrentManagedThreadId || Environment.TickCount64 < nextPoll) return;
        running = true;
        nextPoll = Environment.TickCount64 + 150;
        try
        {
            string request = Path.Combine(folder, $"{sequence}.req");
            if (!File.Exists(request)) return;
            Plain(request);
            int id = sequence++;
            object reply;
            try
            {
                Check(new FileInfo(request).Length <= 256, "SIZE");
                var fields = File.ReadAllText(request).Split(' ');
                Check(fields.Length == 5 && fields[0] == id.ToString(), "FORMAT");
                byte[] body = Encoding.ASCII.GetBytes(string.Join(' ', fields[..4]));
                Check(CryptographicOperations.FixedTimeEquals(HMACSHA256.HashData(key, body),
                      Convert.FromHexString(fields[4])), "AUTH");
                long age = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() - long.Parse(fields[1]);
                Check(age is >= 0 and <= 5000, "EXPIRED");
                var result = Execute(fields[2], fields[3]);
                reply = new { id, ok = true, result };
            }
            catch (Exception e)
            {
                reply = new
                {
                    id, ok = false, error = e is InvalidDataException ? e.Message : e.GetType().Name,
                    detail = e is Gssoft.Gscad.Runtime.Exception native ? native.ErrorStatus.ToString() : e.Message,
                    trace = e.StackTrace?.Split(Environment.NewLine).Take(6).ToArray()
                };
            }
            WriteNew($"{id}.json", reply);
        }
        catch (Exception) { App.Idle -= Idle; }
        finally { running = false; }
    }

    private static int Sys(string name) => App.GetSystemVariable(name) switch
    {
        short s => s,
        int n => n,
        _ => throw new InvalidDataException(name)
    };

    private object Execute(string action, string target)
    {
        Check(wmfWindowRequest == null || action == "wmfrestore", "WMF_WINDOW_BUSY");
        Check(!moreInside && (queuedMore == null || action == "dimcheck" && target == "G"), "D05_BUSY");
        var docs = App.DocumentManager;
        Check(docs.IsApplicationContext, "CONTEXT");
        var active = docs.MdiActiveDocument;
        if (action == "registersave")
        {
            // Observe an already saved test D. Never accept a replacement for an
            // existing user file, or any model other than the four fixed objects.
            CheckGrant();
            string path = fixtures["D"];
            Check(target == "D" && hashes[path] == FixtureHash && active != null && active.IsActive &&
                Paths.Equals(active.Name, path) && Paths.Equals(active.Database.Filename, path) &&
                App.IsQuiescent && active.Editor.IsQuiescent && Sys("CMDACTIVE") == 0 && (Sys("DBMOD") & 1) == 0,
                "SAVE_SCOPE");
            string sha = ExportDigest(path);
            Check(sha != FixtureHash && Digest(path) == sha, "SAVE_DIGEST");
            string expected = FrameDigest(active!.Database);
            using var disk = new Database(false, true);
            disk.ReadDwgFile(path, FileOpenMode.OpenForReadAndAllShare, false, "");
            disk.CloseInput(true);
            Check(FrameDigest(disk) == expected && Digest(path) == sha, "SAVE_MODEL");
            hashes[path] = sha;
            return new { path, sha256 = sha, frameDigest = expected };
        }
        var opened = new Dictionary<string, Document>();
        foreach (Document doc in docs)
        {
            string path = doc.Name;
            var alias = fixtures.SingleOrDefault(pair => Paths.Equals(pair.Value, path)).Key;
            Check(alias != null && Paths.Equals(path, doc.Database.Filename), "OTHER_DOCUMENT");
            Verify(path);
            opened.Add(alias!, doc);
        }
        Check(opened.Count == docs.Count &&
            (active == null ? opened.Count == 0 : active.IsActive && opened.Values.Any(d => ReferenceEquals(d, active))),
            "TRANSITION");
        if (active != null)
            Check(App.IsQuiescent && active.Editor.IsQuiescent && Sys("CMDACTIVE") == 0 &&
                  string.IsNullOrEmpty(active.CommandInProgress) && App.GetSystemVariable("CMDNAMES") is "",
                  "BUSY");

        if (action == "status" && target == "-")
        {
            string? alias = opened.SingleOrDefault(p => ReferenceEquals(active, p.Value)).Key;
            return new
            {
                active = active?.Name,
                opened = opened.ToDictionary(p => p.Key, p => p.Value.Name),
                model = active == null ? null : TrialOverview(active, alias!)
            };
        }

        Check(fixtures.ContainsKey(target), "TARGET");
        var pathToActOn = fixtures[target];
        switch (action)
        {
            case "dimcontrol" or "dimregister":
                Check(opened.Count == 1 && ReferenceEquals(active, dimOwner) && active != null &&
                    ReferenceEquals(active, opened.GetValueOrDefault("A")) && !invoking && expectedCommand == null &&
                    pendingWmf == null && !wmfInside && queuedDim == null && !dimInside, "D05_A_ONLY");
                if (action == "dimcontrol" && target == "A") return AddControl(active!);
                Check(action == "dimregister" && target == "G", "D05_REGISTER_G");
                return RegisterMore(active!);
            case "dimcheck" when target == "A":
                MoreGrant();
                Check(opened.Count == 1 && active != null && ReferenceEquals(active, dimOwner) &&
                    ReferenceEquals(active, opened.GetValueOrDefault("A")) && moreControl != null &&
                    moreG == null && moreDisk == null, "D05_AUDIT_A");
                RequireA(active!, active!.Database);
                return new { rows = MoreRead(active.Database), control = moreControl, dbmod = Sys("DBMOD") };
            case "dimattach" or "dimcopynear" or "dimcopystart" or "dimcopyend" or "dimcheck":
                Check(target == "G" && active != null && opened.Count == 2 &&
                    ReferenceEquals(active, opened.GetValueOrDefault("G")) &&
                    ReferenceEquals(dimOwner, opened.GetValueOrDefault("A")), "D05_G_ONLY");
                return MoreGAction(active!, action);
            case "vectoraudit":
                Check(target == "A" && opened.Count == 1 && active != null &&
                    ReferenceEquals(active, opened.GetValueOrDefault("A")), "PROBE_A_ONLY");
                return VectorAudit(active!);
            case "wmffont":
                Check(target == "A" && opened.Count == 1 && active != null &&
                    ReferenceEquals(active, opened.GetValueOrDefault("A")), "WMF_A_ONLY");
                return WmfFont(active!);
            case "wmfarm" or "wmfrestore":
                Check(target == "A" && opened.Count == 1 && active != null &&
                    ReferenceEquals(active, opened.GetValueOrDefault("A")) && !dimInside && queuedDim == null &&
                    !invoking && expectedCommand == null && pendingWmf == null && !wmfInside, "WMF_A_ONLY");
                return WmfWindow(active!, action);
            case "wmfselection" or "wmfmodel" or "wmfstatus":
                Check(target == "A" && opened.Count == 1 && active != null &&
                    ReferenceEquals(active, opened.GetValueOrDefault("A")), "WMF_A_ONLY");
                return WmfTrial(active!, action);
            case "apiprobe":
                Check(target == "A" && opened.Count == 1 && active != null &&
                    ReferenceEquals(active, opened.GetValueOrDefault("A")), "PROBE_A_ONLY");
                RequireBlankSource(active!);
                return ApiProbe(active!);
            case "dimprobecreate" or "dimprobebind" or "dimprobenear" or "dimprobestart" or
                "dimprobeend" or "dimprobeunbind" or "dimprobestatus" or "dimprobeaudit" or "dimproberepaired":
                Check(target == "A" && opened.Count == 1 && active != null &&
                    ReferenceEquals(active, opened.GetValueOrDefault("A")), "PROBE_A_ONLY");
                return action switch
                {
                    "dimprobeaudit" => DimensionAudit(active!),
                    "dimproberepaired" => DimensionRepaired(active!),
                    _ => DimensionProbe(active!, action)
                };
            case "fixturetables":
                Check(target == "C" && active != null && ReferenceEquals(active, opened.GetValueOrDefault("A")),
                    "NEED_A");
                return CreateFixture(target, pathToActOn, active!, alternate: true, tables: true);
            case "fixtureviewports" or "fixtureplotmodel" or "fixtureunlocked":
                Check(target == "C" && active != null && ReferenceEquals(active, opened.GetValueOrDefault("A")),
                    "NEED_A");
                return CreateViewportFixture(pathToActOn, active!, action == "fixtureplotmodel", action == "fixtureunlocked");
            case "testlock" or "lockstatus":
                Check(target == "C" && opened.Count == 2 && active != null && ReferenceEquals(active, opened.GetValueOrDefault("C")),
                    "NEED_C");
                return TrialLock(active!, action == "lockstatus");
            case "viewportsignals":
                Check(target == "C" && opened.Count == 2 && active != null && ReferenceEquals(active, opened.GetValueOrDefault("C")),
                    "NEED_C");
                return TrialViewportSignals(active!);
            case "auditviewports":
                Check(target == "C" && active != null && ReferenceEquals(active, opened.GetValueOrDefault("C")),
                    "NEED_C");
                return AuditViewports(active!);
            case "audittables":
                Check(active != null && ReferenceEquals(active, opened.GetValueOrDefault(target)) &&
                    target is "A" or "C" or "D", "NOT_TABLE_SAMPLE");
                return AuditTables(active!);
            case "reviewclose" or "discardreviewed":
            {
                // Only a fresh, authenticated review of this exact disposable fixture can
                // authorize discarding its in-memory trial. No path comes from the caller.
                var review = reviewed;
                reviewed = null;
                Check(active != null && ReferenceEquals(active, opened.GetValueOrDefault(target)) &&
                      Paths.Equals(active.Name, pathToActOn) && Paths.Equals(active.Database.Filename, pathToActOn)
                      && !invoking && expectedCommand == null && queuedDim == null && !dimInside &&
                      pendingWmf == null && !wmfInside, "NOT_ACTIVE");
                var state = TrialOverview(active!, target);
                string digest = Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(state)));
                if (action == "reviewclose")
                {
                    reviewed = (active!, digest, Environment.TickCount64);
                    return new { target, state, digest };
                }
                Check(review is { } check && ReferenceEquals(check.Doc, active) && check.Digest == digest &&
                    Environment.TickCount64 - check.At < 90000 && Sys("CMDACTIVE") == 0 &&
                    active!.Database.TransactionManager.NumberOfActiveTransactions == 0, "STALE_REVIEW");
                Verify(pathToActOn);
                active!.CloseAndDiscard();
                return new { target, path = pathToActOn, digest, closed = true };
            }
            case "framedrift":
                Check(target == "A" && opened.Count == 1 && active != null &&
                    ReferenceEquals(active, opened.GetValueOrDefault("A")) && !active.IsReadOnly &&
                    Directory.GetParent(folder)!.Name.StartsWith("m3drift", StringComparison.Ordinal), "FRAME_SCOPE");
                return ChangeColumn(active!);
            case "externaladd" or "externaledit" or "externalundo" or "externalredo" or "externalstatus"
                or "externalerase" or "externalrestore" or "externalreerase":
                Check(target == "A" && opened.Count == 1 && active != null &&
                      ReferenceEquals(active, opened.GetValueOrDefault("A")), "EXTERNAL_A_ONLY");
                return External(active!, action);
            case "openreadonly":
                Check(target == "B" && !opened.ContainsKey("B"), "READONLY_TARGET");
                Verify(pathToActOn);
                var readOnly = DocumentCollectionExtension.Open(docs, pathToActOn, true);
                Check(readOnly != null && readOnly.IsReadOnly && Paths.Equals(readOnly.Name, pathToActOn)
                      && Paths.Equals(readOnly.Database.Filename, pathToActOn), "READONLY_NOT_CONFIRMED");
                Verify(pathToActOn);
                return new { action, target, requested = true, path = pathToActOn, readOnly = true };
            case "inspectselection":
            case "pickfirst":
            case "clearfirst":
            case "abort":
                Check(target == "A" && active != null && ReferenceEquals(active, opened.GetValueOrDefault("A")),
                      "NEED_A");
                return RunProbe(active!, action);
            case "register":
                Check(target == "G" && active != null && ReferenceEquals(active, opened.GetValueOrDefault("D"))
                      && !opened.ContainsKey("G"), "REOPEN_TARGET");
                return RegisterExport(pathToActOn);
            case "audit":
                Check(target is "E" or "F" && active != null &&
                      ReferenceEquals(active, opened.GetValueOrDefault(target)), "AUDIT_TARGET");
                return Audit(active!, target, true);
            case "fixtureannotated":
                Check(target == "E" && active != null && ReferenceEquals(active, opened.GetValueOrDefault("A")),
                      "ANNOTATED_TARGET");
                return CreateFixture(target, pathToActOn, active!);
            case "fixturestandards" or "fixturelayout" or "fixturebounds":
                Check(target == (action == "fixturelayout" ? "C" : "B") &&
                      active != null && ReferenceEquals(active, opened.GetValueOrDefault("A")), "NEED_A");
                return CreateFixture(target, pathToActOn, active!, alternate: true, emptyGeometry: action == "fixturebounds");
            case "auditstandards" or "auditlayout":
                Check(target == (action == "auditstandards" ? "B" : "C") && specialized.Contains(target) &&
                      active != null && ReferenceEquals(active, opened.GetValueOrDefault(target)), "AUDIT_TARGET");
                return AuditStandards(active!);
            case "fixture":
                Check(active != null && ReferenceEquals(active, opened.GetValueOrDefault("A")), "NEED_A");
                return CreateFixture(target, pathToActOn);
            case "open":
                Check(!opened.ContainsKey(target), "ALREADY_OPEN");
                if (target == "G" && moreDisk != null)
                    Check(moreG == null && opened.Count == 1 && active != null && ReferenceEquals(active, dimOwner) &&
                        MoreDigest(MoreRead(active.Database)) == moreDisk, "D05_REOPEN_TARGET");
                Verify(pathToActOn);
                docs.AppContextOpenDocument(pathToActOn);
                break;
            case "activate":
                Check(opened.ContainsKey(target) && !ReferenceEquals(active, opened[target]), "NOT_INACTIVE");
                docs.MdiActiveDocument = opened[target];
                break;
            case "close":
                Check(target is not ("E" or "F"), "CLOSE_BLOCKED");
                Check(active != null && ReferenceEquals(active, opened.GetValueOrDefault(target)), "NOT_ACTIVE");
                if (target == "G")
                    Check(Sys("DBMOD") == 0 && FrameDigest(active!.Database) == exportedFrame, "FRAME_CHANGED");
                else Inspect(active!, target);
                Verify(pathToActOn);
                Check(ReferenceEquals(active, docs.MdiActiveDocument) && active!.IsActive &&
                      Paths.Equals(active.Name, pathToActOn) && Paths.Equals(active.Database.Filename, pathToActOn) &&
                      Sys("CMDACTIVE") == 0 && Sys("DBMOD") == 0, "CLOSE_BLOCKED");
                active!.CloseAndDiscard();
                break;
            default: throw new InvalidDataException("ACTION");
        }
        return new { action, target, requested = true };
    }

    private static object Inspect(Document doc, string? closingAlias)
    {
        bool closing = closingAlias != null;
        bool marked = closingAlias is "B" or "C";
        int dbmod = Sys("DBMOD");
        Check(!closing || dbmod == 0, "MODIFIED");
        var db = doc.Database;
        Check(db.TransactionManager.NumberOfActiveTransactions == 0, "TRANSACTION");
        var entities = new List<object>();
        string currentLayer;
        using (var tr = db.TransactionManager.StartTransaction())
        {
            currentLayer = ((LayerTableRecord)tr.GetObject(db.Clayer, OpenMode.ForRead)).Name;
            var model = (BlockTableRecord)tr.GetObject(SymbolUtilityServices.GetBlockModelSpaceId(db), OpenMode.ForRead);
            foreach (ObjectId id in model)
            {
                if (id.IsErased) continue;
                Check(entities.Count < 128, "LIMIT");
                var entity = (Entity)tr.GetObject(id, OpenMode.ForRead);
                if (closing)
                {
                    Check(marked && entities.Count == 0, "UNEXPECTED_MODEL");
                    var (layer, start, end) = Marker(closingAlias!);
                    Check(entity is Line marker && marker.Layer == layer &&
                          marker.StartPoint.Equals(start) && marker.EndPoint.Equals(end), "MARKER");
                }
                object? feature = entity switch
                {
                    Line l => new { start = l.StartPoint.ToArray(), end = l.EndPoint.ToArray() },
                    Circle c => new { center = c.Center.ToArray(), radius = c.Radius },
                    AlignedDimension d => new
                    {
                        a = d.XLine1Point.ToArray(),
                        b = d.XLine2Point.ToArray(),
                        point = d.DimLinePoint.ToArray(),
                        value = d.Measurement
                    },
                    _ => null
                };
                entities.Add(new
                {
                    handle = entity.Handle.ToString(),
                    type = entity.GetType().Name,
                    layer = entity.Layer,
                    feature
                });
            }
            Check(!marked || entities.Count == 1, "MISSING_MARKER");
            tr.Commit();
        }
        Check(Sys("DBMOD") == dbmod && ReferenceEquals(doc, App.DocumentManager.MdiActiveDocument), "CHANGED");
        return new { path = db.Filename, readOnly = doc.IsReadOnly, dbmod, currentLayer, count = entities.Count, entities };
    }
}

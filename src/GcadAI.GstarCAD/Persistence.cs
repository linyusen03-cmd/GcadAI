#if GCADAI_CONTROLLED
using System.Security.Cryptography;
using GcadAI.Core;
using GcadAI.Operations;
using GcadAI.Parameters;
using GcadAI.Protocol;
using Gssoft.Gscad.ApplicationServices;
using Gssoft.Gscad.DatabaseServices;
using App = Gssoft.Gscad.ApplicationServices.Core.Application;

namespace GcadAI.GstarCAD;

// Whole-document persistence is a separate, non-undoable job. No open transaction
// and no command text supplied by a client can enter the native save routine.
internal sealed partial class CadDispatcher
{
    private sealed record ModelStamp(int Count, int Insunits, string Digest, SortedDictionary<string, string> Groups);
    private sealed record FilePlan(string Source, string Destination, bool InPlace, string SourceHash,
        int Dbmod, ModelStamp Model, DwgVersion Version, string? Backup, string? Pending,
        string? PreviousBak, string? PreviousBakHash)
    {
        public object Preview => new
        {
            dry_run = true, committed = false, mode = InPlace ? "save" : "save_as",
            source = Source, destination = Destination, source_sha256 = SourceHash, source_dbmod = Dbmod,
            includes_all_unsaved_changes = true, overwrites_source = InPlace, changes_active_path = false,
            dwg_version = Version.ToString(), affected_count = Model.Count, model_digest = Model.Digest,
            groups = Model.Groups, backup = Backup, pending = Pending,
            previous_bak_copy = PreviousBak, previous_bak_sha256 = PreviousBakHash
        };
    }

    private static void PlainFilePath(string path, bool exists, string extension = ".dwg")
    {
        Rejection.Require(Path.IsPathFullyQualified(path) && path.Length is > 6 and <= 480 &&
            char.IsAsciiLetter(path[0]) && path[1] == ':' && path[2] == '\\' && !path[2..].Contains(':') &&
            string.Equals(Path.GetFullPath(path), path, StringComparison.Ordinal) &&
            string.Equals(Path.GetExtension(path), extension, StringComparison.OrdinalIgnoreCase) &&
            !path.Split('\\').Any(x => x.EndsWith('.') || x.EndsWith(' ') || x.Any(char.IsControl)) &&
            !path[3..].Any(c => Path.GetInvalidFileNameChars().Contains(c) && c != '\\'),
            "BAD_OUTPUT", "需使用本机完整、规范的 DWG 路径。");
        string stem = Path.GetFileName(path).Split('.')[0].TrimEnd().ToUpperInvariant();
        Rejection.Require(stem.Length > 0 && stem is not ("CON" or "PRN" or "AUX" or "NUL" or "CONIN$" or "CONOUT$") &&
            !(stem.Length == 4 && (stem.StartsWith("COM", StringComparison.Ordinal)
                || stem.StartsWith("LPT", StringComparison.Ordinal)) && "0123456789¹²³".Contains(stem[3])),
            "BAD_OUTPUT", "文件名不能使用设备名。");
        for (var dir = new FileInfo(path).Directory; dir != null; dir = dir.Parent)
            Rejection.Require(dir.Exists && !dir.Attributes.HasFlag(FileAttributes.ReparsePoint),
                "BAD_OUTPUT", "保存目录必须已存在，且不得为重定向路径。");
        if (exists)
            Rejection.Require(File.Exists(path) && !File.GetAttributes(path).HasFlag(FileAttributes.ReparsePoint),
                "BAD_OUTPUT", "源文件不存在或已重定向。");
        else
            Rejection.Require(!Path.Exists(path) && new FileInfo(path).LinkTarget == null, "OUTPUT_EXISTS",
                "另存目标、备份或暂存路径已被占用。不会覆盖。");
    }

    private static string FileHash(string path, string extension = ".dwg")
    {
        PlainFilePath(path, true, extension);
        using var input = File.Open(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        Rejection.Require(input.Length > 6, "BAD_OUTPUT", "DWG 数据不完整。");
        return Convert.ToHexString(SHA256.HashData(input));
    }

    private static ModelStamp Stamp(Database db, Document? doc)
    {
        Rejection.Require(!db.IsPartiallyOpened && db.TileMode && db.TransactionManager.NumberOfActiveTransactions == 0,
            "UNSUPPORTED_CONTEXT", "仅允许完整打开的模型空间，保存不能嵌套在事务中。");
        using var tx = db.TransactionManager.StartTransaction();
        var context = doc == null ? new DrawingContext(db, tx) :
            new DrawingContext(doc, tx, new Obj { ["document_id"] = "save", ["space"] = "Model" });
        Rejection.Require(context.Owner.ObjectId == SymbolUtilityServices.GetBlockModelSpaceId(db),
            "WRONG_DOCUMENT", "模型空间与图纸不一致。");
        var members = new SortedDictionary<long, string>();
        foreach (ObjectId id in context.Owner)
        {
            if (id.IsNull || id.IsErased) continue;
            Rejection.Require(members.Count < 250000, "SCAN_LIMIT", "模型超过 25 万对象，无法完整核对，本次未保存。");
            var entity = context.Read<Entity>(id);
            members.Add(entity.Handle.Value, Operations.Snapshot.EntityData(context, entity).Str("etag"));
        }
        var groups = GroupStore.Digests(context);
        var result = new ModelStamp(members.Count, (int)db.Insunits, Wire.Digest(members), groups);
        tx.Commit();
        return result;
    }

    private FilePlan PrepareFile(Document doc, DrawingState state, Request request)
    {
        RequireVersion(doc, state, request);
        Rejection.Require(broker.Host.Controlled && _fixtures == null && state.IsModelSpace &&
            !state.IsReadOnly && App.IsQuiescent && doc.Editor.IsQuiescent && !broker.Blocked &&
            !doc.Database.IsPartiallyOpened && state.Unit is "mm" or "m",
            "SCOPE_DENIED", "保存要求当前完整打开的可写模型处于空闲状态。");
        bool replace = request.Method == "save";
        var args = Json.Import(request.Args!.Value);
        if (replace) args.Only("document_id", "if_revision", "space", "expected_insunits", "confirm_all_changes",
            "confirm_replace", "preserve_previous_bak");
        else args.Only("document_id", "if_revision", "space", "expected_insunits", "confirm_all_changes", "destination");
        Rejection.Require(args.Bool("confirm_all_changes") && (!replace || args.Bool("confirm_replace")),
            "APPROVAL_REQUIRED", "预检必须明确保存整张图的所有未保存修改。原位保存还需确认替换源文件。");
        var db = doc.Database;
        Rejection.Require(args.Int("expected_insunits", 1, 255) == (int)db.Insunits,
            "UNIT_MISMATCH", "保存前单位已改变。");
        var path = state.FullName;
        var output = replace ? path : args.Str("destination", null, 480);
        var hash = FileHash(path);
        var version = db.OriginalFileVersion;
        Rejection.Require(version is DwgVersion.AC1032 or DwgVersion.AC1027 or DwgVersion.AC1024 or DwgVersion.AC1021,
            "UNSUPPORTED_FORMAT", "未验证原文件格式，禁止隐式转换。");
        int dbmod = Sys("DBMOD");
        string key = Wire.Digest(new { hash, plan = request.PlanDigest() })[..24];
        string? backup = null, pending = null, previous = null, previousHash = null;
        if (replace)
        {
            Rejection.Require(dbmod != 0, "NO_CHANGES", "当前没有待保存的修改。");
            backup = Path.Combine(Path.GetDirectoryName(path)!, $"GcadAI-{key}-before.dwg");
            PlainFilePath(backup, false);
            string bak = Path.ChangeExtension(path, ".bak");
            if (Path.Exists(bak) || new FileInfo(bak).LinkTarget != null)
            {
                Rejection.Require(args.Bool("preserve_previous_bak"), "BACKUP_EXISTS",
                    "浩辰保存时会更新已有 .bak。请确认归档旧备份，或另存至新路径。");
                previous = Path.Combine(Path.GetDirectoryName(path)!, $"GcadAI-{key}-previous.bak");
                PlainFilePath(previous, false, ".bak");
                previousHash = FileHash(bak, ".bak");
            }
        }
        else
        {
            PlainFilePath(output, false);
            pending = Path.Combine(Path.GetDirectoryName(output)!, $"GcadAI-{key}-pending.dwg");
            PlainFilePath(pending, false);
            Rejection.Require(!StringComparer.OrdinalIgnoreCase.Equals(output, pending) &&
                !App.DocumentManager.Cast<Document>().Any(item => StringComparer.OrdinalIgnoreCase.Equals(item.Name, output)),
                "OUTPUT_EXISTS", "另存目标已占用。");
        }
        var model = Stamp(db, doc);
        Rejection.Require(dbmod == Sys("DBMOD") && state.Revision == Revision,
            "STALE_READ", "保存预检过程中 DWG 已发生变化。");
        return new FilePlan(path, output, replace, hash, dbmod, model, version, backup, pending, previous, previousHash);
    }

    private static string VerifyFile(FilePlan plan, string file, Database original)
    {
        var hash = FileHash(file);
        using var disk = new Database(false, true);
        disk.ReadDwgFile(file, FileOpenMode.OpenForReadAndAllShare, false, "");
        disk.CloseInput(true);
        Rejection.Require(disk.BlockTableId != original.BlockTableId &&
            string.Equals(disk.Filename, file, StringComparison.OrdinalIgnoreCase) &&
            disk.OriginalFileVersion == plan.Version && Wire.Digest(Stamp(disk, null)) == Wire.Digest(plan.Model) &&
            FileHash(file) == hash, "PERSISTENCE_MISMATCH", "磁盘图纸、版本、签名或构件记录与预检不符。");
        return hash;
    }

    private object Persist(Document doc, DrawingState state, Job job)
    {
        var request = job.Request;
        try
        {
            if (request.Action == "validate")
            {
                var preview = PrepareFile(doc, state, request).Preview;
                Rejection.Require(Check(job).State == state, "STALE_READ", "预检时图纸已切换。");
                return PlanResult(request, state, preview);
            }
            Rejection.Require(request.Action == "apply" && request.Approval != null,
                "APPROVAL_REQUIRED", "缺少本次保存授权。");
            _plans.Check(request, state.Revision);
            using var locked = doc.LockDocument();
            Rejection.Require(Check(job).State == state, "STALE_PLAN", "取得文档锁后目标已变化。");
            var plan = PrepareFile(doc, state, request);
            var digest = _plans.Consume(request, state.Revision);
            Rejection.Require(digest != null && Wire.Digest(plan.Preview) == digest,
                "STALE_PLAN", "磁盘文件、模型、修改标记或另存目标发生变化。");
            var db = doc.Database;
            _undo.Clear();
            _proof = null;
            job.CheckCancellation();
            if (plan.InPlace)
            {
                if (plan.PreviousBak != null)
                {
                    File.Copy(Path.ChangeExtension(plan.Source, ".bak"), plan.PreviousBak, overwrite: false);
                    Rejection.Require(FileHash(plan.PreviousBak, ".bak") == plan.PreviousBakHash,
                        "BACKUP_FAILED", "旧 .bak 归档校验失败。");
                }
                File.Copy(plan.Source, plan.Backup!, overwrite: false);
                Rejection.Require(FileHash(plan.Backup!) == plan.SourceHash, "BACKUP_FAILED", "保存前副本核对失败。");
                string bak = Path.ChangeExtension(plan.Source, ".bak");
                Rejection.Require(plan.PreviousBak == null ? !Path.Exists(bak) && new FileInfo(bak).LinkTarget == null :
                    FileHash(bak, ".bak") == plan.PreviousBakHash, "STALE_PLAN", "同名备份在保存前已变化。");
            }
            else
            {
                PlainFilePath(plan.Destination, false);
                PlainFilePath(plan.Pending!, false);
            }
            Rejection.Require(Check(job).State == state && Sys("DBMOD") == plan.Dbmod &&
                FileHash(plan.Source) == plan.SourceHash && db.TransactionManager.NumberOfActiveTransactions == 0,
                "STALE_PLAN", "执行保存前，图纸状态或源文件已变化。");
            log("save_begin", new { request.RequestId, request.Method, plan.Source, plan.Destination,
                plan.Backup, plan.Pending, plan.SourceHash, plan.Dbmod });
            job.BeginCommit();
            db.SaveAs(plan.Pending ?? plan.Source, plan.InPlace, plan.Version, db.SecurityParameters);
            if (plan.InPlace) job.MarkCommitted();
            string hash = VerifyFile(plan, plan.Pending ?? plan.Source, db);
            void VerifySource()
            {
                Rejection.Require(ReferenceEquals(doc, App.DocumentManager.MdiActiveDocument) && doc.IsActive &&
                    Binding.MatchesNamedDrawing(App.GetSystemVariable("DWGTITLED"), doc.Name, db.Filename, plan.Source) &&
                    doc.Database.BlockTableId == db.BlockTableId && !doc.IsReadOnly &&
                    (plan.InPlace ? (Sys("DBMOD") & 1) == 0 && FileHash(plan.Source) == hash :
                        Sys("DBMOD") == plan.Dbmod && FileHash(plan.Source) == plan.SourceHash) &&
                    Wire.Digest(Stamp(db, doc)) == Wire.Digest(plan.Model),
                    "PERSISTENCE_MISMATCH", "保存后的源图状态或模型不符，已停止写入。");
            }
            VerifySource();
            if (!plan.InPlace)
            {
                PlainFilePath(plan.Destination, false);
                File.Move(plan.Pending!, plan.Destination, overwrite: false);
                job.MarkCommitted();
                Rejection.Require(FileHash(plan.Destination) == hash, "PERSISTENCE_MISMATCH", "另存副本摘要不符。");
                VerifySource();
            }
            return new
            {
                verified = true, changed = false, revision = Revision,
                receipt = new
                {
                    mode = request.Method, plan_id = request.ValidationId, source = plan.Source,
                    destination = plan.Destination, backup = plan.Backup, source_saved = plan.InPlace,
                    previous_bak_copy = plan.PreviousBak, previous_bak_sha256 = plan.PreviousBakHash,
                    disk_verified = true, sha256 = hash, source_sha256_before = plan.SourceHash,
                    dbmod_before = plan.Dbmod, dbmod_after = Sys("DBMOD"), affected_count = plan.Model.Count,
                    model_digest = plan.Model.Digest, groups = plan.Model.Groups
                }
            };
        }
        catch (Fault e) { throw OperationError(e); }
    }
}
#endif

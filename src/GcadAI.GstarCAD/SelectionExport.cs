#if GCADAI_CONTROLLED
using GcadAI.Core;
using GcadAI.Operations;
using GcadAI.Parameters;
using GcadAI.Protocol;
using Gssoft.Gscad.ApplicationServices;
using Gssoft.Gscad.DatabaseServices;
using Gssoft.Gscad.Geometry;
using App = Gssoft.Gscad.ApplicationServices.Core.Application;
using Pos = GcadAI.Operations.Coordinates;

namespace GcadAI.GstarCAD;

internal sealed partial class CadDispatcher
{
    private sealed record SelectionDigest(int Units, string[] Objects, Obj Layers, Obj Styles, Obj Lines, Obj Blocks)
    {
        public string Signature => Wire.Digest(new { Units, Objects, layers = Layers.Digest(),
            styles = Styles.Digest(), lines = Lines.Digest(), blocks = Blocks.Digest() });
    }

    // Handles are local to each database. Compare the selected entities as a multiset,
    // including definition content, visual properties and dependent symbol records.
    private static SelectionDigest DescribeSelection(DrawingContext c, IEnumerable<Entity> entities)
    {
        var layers = new Obj();
        var styles = new Obj();
        var lines = new Obj();
        var blocks = new Obj();
        int budget = 50000;
        void LineType(ObjectId id)
        {
            var line = c.Read<LinetypeTableRecord>(id);
            if (lines.Has(line.Name)) return;
            if (line.IsDependent || line.NumDashes > 256 || Enumerable.Range(0, line.NumDashes).Any(i =>
                !line.ShapeStyleAt(i).IsNull || line.ShapeNumberAt(i) != 0 || !string.IsNullOrEmpty(line.TextAt(i))))
                throw new Fault("PROTECTED_STYLE", "不写出外部或含形符、文字的复杂线型。");
            lines[line.Name] = new Obj
            {
                ["length"] = line.PatternLength,
                ["dashes"] = Enumerable.Range(0, line.NumDashes).Select(i => line.DashLengthAt(i)).ToArray()
            };
        }
        void Symbols(Entity e)
        {
            if (--budget < 0) throw new Fault("BATCH_LIMIT", "选集依赖超过 50000 个对象。");
            if (!layers.Has(e.Layer))
            {
                var layer = c.Layer(e.Layer);
                var row = DrawingContext.DescribeLayer(layer);
                row.Remove("handle");
                row["linetype"] = c.Read<LinetypeTableRecord>(layer.LinetypeObjectId).Name;
                layers[e.Layer] = row;
                LineType(layer.LinetypeObjectId);
            }
            LineType(e.LinetypeId);
            var sid = e switch { DBText t => t.TextStyleId, MText m => m.TextStyleId, _ => ObjectId.Null };
            if (sid.IsNull) return;
            var style = c.Read<TextStyleTableRecord>(sid);
            if (style.IsDependent || style.IsShapeFile) throw new Fault("PROTECTED_STYLE", "外部或形文件文字样式。");
            styles[style.Name] = new Obj
            {
                ["font"] = style.FileName ?? "", ["big_font"] = style.BigFontFileName ?? "",
                ["height"] = style.TextSize, ["width_factor"] = style.XScale, ["oblique"] = style.ObliquingAngle
            };
        }
        string Describe(Entity e)
        {
            Symbols(e);
            if (e is BlockReference insert)
            {
                BlockReader.GuardReference(c, insert);
                BlockObjects.Plain(insert);
                if (!blocks.Has(insert.Name))
                {
                    var def = c.Read<BlockTableRecord>(insert.BlockTableRecord);
                    var row = BlockObjects.Metadata(def);
                    row["members"] = BlockObjects.Members(c, def).Select(m =>
                    {
                        Symbols(m);
                        return BlockObjects.Portable(c, m).Digest();
                    }).Order(StringComparer.Ordinal).ToArray();
                    blocks.Add(insert.Name, row);
                }
                foreach (ObjectId id in insert.AttributeCollection)
                {
                    var attr = c.Read<AttributeReference>(id);
                    BlockObjects.Plain(attr);
                    if (attr.HasFields || attr.IsMTextAttribute)
                        throw new Fault("PROTECTED_ATTRIBUTE", "不导出含字段或多行属性的参照。");
                    Symbols(attr);
                }
            }
            else BlockObjects.Guard(e);
            return BlockObjects.Portable(c, e).Digest();
        }
        var signatures = entities.Select(Describe).Order(StringComparer.Ordinal).ToArray();
        return new SelectionDigest((int)c.Db.Insunits, signatures, layers, styles, lines, blocks);
    }

    private sealed record SelectionPlan(string Source, string Destination, string SourceHash, int Dbmod,
        string SourceModel, DwgVersion Version, Point3d BasePoint, ObjectId[] Objects, SelectionDigest Data)
    {
        public object Preview => new
        {
            dry_run = true, committed = false, mode = "export_selection", source = Source, destination = Destination,
            source_sha256 = SourceHash, source_dbmod = Dbmod, source_model_digest = SourceModel,
            base_point = Pos.XYZ(BasePoint), coordinate_mode = "preserve_wcs_set_insbase",
            handles = Objects.Select(id => DrawingContext.Hex(id.Handle)).ToArray(),
            affected_count = Objects.Length, dwg_version = Version.ToString(), model_digest = Data.Signature,
            layers = Data.Layers.Keys, text_styles = Data.Styles.Keys, blocks = Data.Blocks.Keys,
            linetypes = Data.Lines.Keys, changes_active_path = false, source_saved = false
        };
    }

    private SelectionPlan PrepareSelection(Document doc, DrawingState state, Request request)
    {
        RequireVersion(doc, state, request);
        var db = doc.Database;
        Rejection.Require(broker.Host.Controlled && _fixtures == null && state.IsModelSpace && !state.IsReadOnly
            && App.IsQuiescent && doc.Editor.IsQuiescent && !broker.Blocked && !db.IsPartiallyOpened
            && state.Unit is "mm" or "m", "SCOPE_DENIED", "要求受控版、完整模型空间和空闲可写原图。");
        var args = Json.Import(request.Args!.Value);
        args.Only("document_id", "if_revision", "space", "expected_insunits", "destination", "base_point", "targets");
        Rejection.Require((int)db.Insunits == args.Int("expected_insunits", 1, 255), "UNIT_MISMATCH", "单位不符。");
        var basePoint = Pos.Point(args.Get("base_point"), "base_point");
        var file = args.Str("destination", null, 480);
        PlainFilePath(file, false);
        Rejection.Require(!App.DocumentManager.Cast<Document>().Any(d => StringComparer.OrdinalIgnoreCase.Equals(d.Name, file)
            || StringComparer.OrdinalIgnoreCase.Equals(d.Database.Filename, file)), "OUTPUT_EXISTS", "目标已打开。");
        var version = db.OriginalFileVersion;
        Rejection.Require(version is DwgVersion.AC1032 or DwgVersion.AC1027 or DwgVersion.AC1024 or DwgVersion.AC1021,
            "UNSUPPORTED_FORMAT", "不支持的原图版本。");
        int mod = Sys("DBMOD");
        var hash = FileHash(state.FullName);
        var model = Wire.Digest(Stamp(db, doc));
        var plan = ReadTransaction(doc, tx =>
        {
            var c = new DrawingContext(doc, tx, args);
            var selected = BlockObjects.Targets(c, args, 10000);
            return new SelectionPlan(state.FullName, file, hash, mod, model, version, basePoint,
                selected.Select(e => e.ObjectId).ToArray(), DescribeSelection(c, selected));
        });
        Rejection.Require(mod == Sys("DBMOD") && Revision == state.Revision, "STALE_READ", "预检期间原图变化。");
        return plan;
    }

    private static void VerifySelection(Database copy, Database original, SelectionPlan plan)
    {
        Rejection.Require(copy.BlockTableId != original.BlockTableId && copy.TileMode
            && copy.Insbase.DistanceTo(plan.BasePoint) <= 1e-8, "PERSISTENCE_MISMATCH", "独立数据库或插入基点不符。");
        using var tx = copy.TransactionManager.StartTransaction();
        var c = new DrawingContext(copy, tx);
        Rejection.Require(GroupStore.Digests(c).Count == 0, "PROTECTED_GROUP", "选集副本不能含有参数组记录。");
        var members = c.Owner.Cast<ObjectId>().Where(id => !id.IsNull && !id.IsErased).Select(c.Read<Entity>).ToArray();
        var actual = DescribeSelection(c, members);
        Rejection.Require(actual.Signature == plan.Data.Signature, "PERSISTENCE_MISMATCH",
            "独立图核对不符。" + string.Join(",", new[]
            {
                actual.Units == plan.Data.Units ? "" : "units",
                actual.Objects.SequenceEqual(plan.Data.Objects) ? "" : "geometry",
                actual.Layers.Digest() == plan.Data.Layers.Digest() ? "" : "layers",
                actual.Styles.Digest() == plan.Data.Styles.Digest() ? "" : "text_styles",
                actual.Lines.Digest() == plan.Data.Lines.Digest() ? "" : "linetypes",
                actual.Blocks.Digest() == plan.Data.Blocks.Digest() ? "" : "blocks"
            }.Where(k => k.Length > 0)));
        tx.Commit();
    }

    private object ExportSelection(Document doc, DrawingState state, Job job)
    {
        var request = job.Request;
        try
        {
            if (request.Action == "validate")
            {
                var preview = PrepareSelection(doc, state, request).Preview;
                Rejection.Require(Check(job).State == state, "STALE_READ", "选集预检时图纸已切换。");
                return PlanResult(request, state, preview);
            }
            Rejection.Require(request.Action == "apply" && request.Approval != null,
                "APPROVAL_REQUIRED", "缺少本次选集写出授权。");
            _plans.Check(request, state.Revision);
            using var locked = doc.LockDocument();
            Rejection.Require(Check(job).State == state, "STALE_PLAN", "取得文档锁后原图变化。");
            var plan = PrepareSelection(doc, state, request);
            Rejection.Require(_plans.Consume(request, state.Revision) == Wire.Digest(plan.Preview),
                "STALE_PLAN", "选集、依赖、文件或基点变化。");
            var db = doc.Database;
            string pending = Path.Combine(Path.GetDirectoryName(plan.Destination)!, $"GcadAI-{Guid.NewGuid():N}-selection.dwg");
            PlainFilePath(pending, false);
            void Source()
            {
                Rejection.Require(Check(job).State == state && Sys("DBMOD") == plan.Dbmod
                    && FileHash(plan.Source) == plan.SourceHash && db.TransactionManager.NumberOfActiveTransactions == 0
                    && Wire.Digest(Stamp(db, doc)) == plan.SourceModel,
                    "PERSISTENCE_MISMATCH", "原图身份、磁盘摘要、模型或修改标记异常。");
            }
            _undo.Clear();
            _proof = null;
            Source();
            job.CheckCancellation();
            using var ids = new ObjectIdCollection(plan.Objects);
            using var output = db.Wblock(ids, Point3d.Origin);
            Rejection.Require(output.BlockTableId != db.BlockTableId, "WRONG_DATABASE", "未获得独立数据库。");
            output.Insunits = db.Insunits;
            output.Insbase = plan.BasePoint;
            VerifySelection(output, db, plan);
            Source();
            PlainFilePath(plan.Destination, false);
            PlainFilePath(pending, false);
            log("selection_begin", new { request.RequestId, plan.Source, plan.Destination, pending, plan.Data.Signature });
            job.BeginCommit();
            output.SaveAs(pending, false, plan.Version, db.SecurityParameters);
            string hash = FileHash(pending);
            using (var disk = new Database(false, true))
            {
                disk.ReadDwgFile(pending, FileOpenMode.OpenForReadAndAllShare, false, "");
                disk.CloseInput(true);
                Rejection.Require(disk.OriginalFileVersion == plan.Version &&
                    StringComparer.OrdinalIgnoreCase.Equals(disk.Filename, pending), "PERSISTENCE_MISMATCH", "重开版本或路径异常。");
                VerifySelection(disk, db, plan);
            }
            Source();
            PlainFilePath(plan.Destination, false);
            Rejection.Require(FileHash(pending) == hash, "PERSISTENCE_MISMATCH", "暂存件变化。");
            File.Move(pending, plan.Destination, overwrite: false);
            job.MarkCommitted();
            Rejection.Require(FileHash(plan.Destination) == hash, "PERSISTENCE_MISMATCH", "目标 DWG 摘要变化。");
            Source();
            return new
            {
                verified = true, changed = false, revision = Revision,
                receipt = new
                {
                    mode = request.Method, plan_id = request.ValidationId, source = plan.Source, destination = plan.Destination,
                    source_saved = false, disk_verified = true, sha256 = hash, source_sha256_before = plan.SourceHash,
                    base_point = Pos.XYZ(plan.BasePoint), dbmod_before = plan.Dbmod, dbmod_after = Sys("DBMOD"),
                    affected_count = plan.Objects.Length, model_digest = plan.Data.Signature,
                    blocks = plan.Data.Blocks.Keys, layers = plan.Data.Layers.Keys, text_styles = plan.Data.Styles.Keys
                }
            };
        }
        catch (Fault error) { throw OperationError(error); }
    }
}
#endif

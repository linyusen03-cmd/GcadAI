using GcadAI.Core;
using GcadAI.Protocol;
using Gssoft.Gscad.ApplicationServices;
using Gssoft.Gscad.DatabaseServices;
using Gssoft.Gscad.Geometry;
using App = Gssoft.Gscad.ApplicationServices.Core.Application;

namespace GcadAI.GstarCAD;

internal sealed class Drawing(Database db) : IDrawing
{
    // Bounded read-only inspection. Never open model space, block definitions or entities.
    public static object LayerSummary(Database database)
    {
        using var tr = database.TransactionManager.StartTransaction();
        var table = (LayerTable)tr.GetObject(database.LayerTableId, OpenMode.ForRead);
        var current = (LayerTableRecord)tr.GetObject(database.Clayer, OpenMode.ForRead);
        var sample = new List<string>();
        int count = 0;
        foreach (ObjectId id in table)
        {
            if (id.IsErased) continue;
            count++;
            if (sample.Count < 8)
                sample.Add(((LayerTableRecord)tr.GetObject(id, OpenMode.ForRead)).Name);
        }
        var result = new { currentLayer = current.Name, currentLocked = current.IsLocked, layerCount = count, sample };
        tr.Commit();
        return result;
    }

    public static int Validate(Database db, Request request)
    {
        var snapshot = new Drawing(db).Read();
        snapshot.Validate(request.Operations!);
        return snapshot.Entities.Count;
    }

    public static object Query(Database db, string[]? handles, long revision) =>
        new Drawing(db).Read().Project(handles, revision);

    public static object Apply(Document doc, Job job, Action confirmTarget, Action<Snapshot, Snapshot> record)
    {
        // Invoked only inside the registered modal command, with the host's document lock.
        Rejection.Require(doc.Database.TransactionManager.NumberOfActiveTransactions == 0,
            "OUTER_TRANSACTION", "当前存在外层事务，无法保证独立提交。");
        var result = Batch.Apply(new Drawing(doc.Database), job, () =>
        {
            confirmTarget();
            MarkGraphics(doc);
        }, record);
        doc.Editor.Regen();
        RequireDirty();
        return result;
    }

    // A managed line can be present in a new read transaction yet DBMOD can still be zero.
    // Verify the host's real database-modified flag instead of guessing from a successful Commit.
    public static void MarkGraphics(Document doc)
    {
        doc.TransactionManager.QueueForGraphicsFlush();
        RequireDirty();
    }

    public static void RequireDirty() =>
        Rejection.Require((Convert.ToInt32(App.GetSystemVariable("DBMOD")) & 1) == 1, "DIRTY_FLAG_MISSING",
            "浩辰未标记对象数据库修改，不能确认本批次的修改标记。");

    public Snapshot Read()
    {
        using var tr = db.TransactionManager.StartTransaction();
        var result = Inspect(db, tr);
        tr.Commit();
        return result;
    }

    public IEdit Begin() => new Edit(db);

    private static Snapshot Inspect(Database database, Transaction tr)
    {
        var layers = new List<LayerInfo>();
        var styles = new List<StyleInfo>();
        var entities = new Dictionary<string, EntityRow>(StringComparer.OrdinalIgnoreCase);
        var table = (LayerTable)tr.GetObject(database.LayerTableId, OpenMode.ForRead);
        foreach (ObjectId id in table)
        {
            var layer = (LayerTableRecord)tr.GetObject(id, OpenMode.ForRead);
            layers.Add(new LayerInfo(layer.Name, layer.IsLocked, layer.IsOff, layer.IsFrozen,
                layer.IsDependent, layer.IsPlottable, id == database.Clayer));
        }
        var dimTable = (DimStyleTable)tr.GetObject(database.DimStyleTableId, OpenMode.ForRead);
        foreach (ObjectId id in dimTable)
        {
            var style = (DimStyleTableRecord)tr.GetObject(id, OpenMode.ForRead);
            var text = (TextStyleTableRecord)tr.GetObject(style.Dimtxsty, OpenMode.ForRead);
            styles.Add(new StyleInfo(style.Name, style.Dimscale, text.TextSize > 0 ? text.TextSize : style.Dimtxt,
                style.Dimlfac, text.Name, style.IsDependent, id == database.Dimstyle));
        }
        var model = (BlockTableRecord)tr.GetObject(SymbolUtilityServices.GetBlockModelSpaceId(database),
            OpenMode.ForRead);
        foreach (ObjectId id in model)
        {
            if (id.IsErased) continue;
            Rejection.Require(entities.Count < 128, "MODEL_LIMIT", "超出 M1 专用测试图范围。");
            var entity = (Entity)tr.GetObject(id, OpenMode.ForRead);
            string h = entity.Handle.ToString();
            var row = entity switch
            {
                Line line => new EntityRow(h, "line", line.Layer, line.StartPoint.ToArray(), line.EndPoint.ToArray()),
                AlignedDimension d => new EntityRow(h, "dimAligned", d.Layer, A: d.XLine1Point.ToArray(),
                    B: d.XLine2Point.ToArray(), LinePoint: d.DimLinePoint.ToArray(), Style: d.DimensionStyleName,
                    Scale: d.Dimscale, Measurement: d.Measurement, Text: d.DimensionText),
                _ => new EntityRow(h, entity.GetType().Name, entity.Layer)
            };
            entities.Add(h, row);
        }
        return new Snapshot(layers.ToArray(), styles.ToArray(), entities);
    }

    private sealed class Edit(Database db) : IEdit
    {
        private readonly Transaction _tr = db.TransactionManager.StartTransaction();

        public Snapshot Inspect() => Drawing.Inspect(db, _tr);

        public string Perform(Operation op)
        {
            var modelId = SymbolUtilityServices.GetBlockModelSpaceId(db);
            if (op.Op == "setLine")
            {
                var id = db.GetObjectId(false, new Handle(Convert.ToInt64(op.Handle, 16)), 0);
                var line = (Line)_tr.GetObject(id, OpenMode.ForWrite);
                Rejection.Require(line.OwnerId == modelId && line.Layer == op.Layer, "STALE_OBJECT", "目标所有者或图层不符。");
                line.StartPoint = Point(op.Start!);
                line.EndPoint = Point(op.End!);
                return line.Handle.ToString();
            }

            var model = (BlockTableRecord)_tr.GetObject(modelId, OpenMode.ForWrite);
            Entity entity = op.Op == "line" ? new Line(Point(op.Start!), Point(op.End!)) : new AlignedDimension();
            try
            {
                entity.SetDatabaseDefaults(db);
                entity.Layer = op.Layer;
                if (entity is AlignedDimension dim)
                {
                    var styles = (DimStyleTable)_tr.GetObject(db.DimStyleTableId, OpenMode.ForRead);
                    dim.DimensionStyle = styles[op.Style!];
                    dim.XLine1Point = Point(op.A!);
                    dim.XLine2Point = Point(op.B!);
                    dim.DimLinePoint = Point(op.LinePoint!);
                    dim.DimensionText = string.Empty;
                    if (op.Scale.HasValue) dim.Dimscale = op.Scale.Value;
                }
                model.AppendEntity(entity);
                _tr.AddNewlyCreatedDBObject(entity, true);
            }
            catch
            {
                entity.Dispose();
                throw;
            }
            // The transaction now owns the object, including the inspection before Commit.
            if (entity is AlignedDimension dimension) dimension.RecomputeDimensionBlock(true);
            return entity.Handle.ToString();
        }

        public void Commit() => _tr.Commit();

        public void Abort() => _tr.Abort();

        public void Dispose() => _tr.Dispose();

        private static Point3d Point(double[] xyz) => new(xyz[0], xyz[1], xyz[2]);
    }
}

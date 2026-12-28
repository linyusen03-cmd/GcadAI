// Adapted from AI-GCAD Bridge 0.8.0 for GcadAI 2026.
#nullable disable
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using Gssoft.Gscad.ApplicationServices;
using Gssoft.Gscad.DatabaseServices;
using Gssoft.Gscad.Geometry;
using Transaction = Gssoft.Gscad.DatabaseServices.Transaction;

namespace GcadAI.Operations
{
    /// <summary>All references in a context are local to one transaction on the CAD thread.</summary>
    internal sealed class DrawingContext
    {
        public readonly HashSet<ObjectId> LocalDefinitions = new();
        public readonly Dictionary<long, string> StyleSources = new();
        public int DefinitionMembers;
        public readonly Document Doc;
        public readonly Database Db;
        public readonly Transaction Tx;
        public readonly string Space;
        public readonly BlockTableRecord Owner;
        public readonly LayerTable Layers;
        public readonly string DocId;
        private readonly ObjectId layerTableId;
        private readonly ObjectId blockTableId;
        private readonly string filename;
        public readonly Dictionary<string, LayerTableRecord> LayerCache = new Dictionary<string, LayerTableRecord>(StringComparer.OrdinalIgnoreCase);
#if GCADAI_LAB_IO || GCADAI_CONTROLLED
        // Read-only model inspection in a standalone database. Never borrow the
        // active document's owner, symbol tables, cache or transaction.
        internal DrawingContext(Database side, Transaction tx)
        {
            Doc = null;
            Db = side;
            Tx = tx;
            layerTableId = side.LayerTableId;
            blockTableId = side.BlockTableId;
            filename = side.Filename;
            DocId = "side-database";
            Space = "Model";
            Owner = Read<BlockTableRecord>(SymbolUtilityServices.GetBlockModelSpaceId(side));
            Layers = Read<LayerTable>(layerTableId);
            if (Owner.Database.BlockTableId != blockTableId || Layers.ObjectId != layerTableId)
                throw new Fault("WRONG_DATABASE", "Side database and transaction differ.");
        }
#endif
        internal DrawingContext(DrawingContext parent, BlockTableRecord owner)
        {
            Doc = parent.Doc;
            Db = parent.Db;
            layerTableId = parent.layerTableId;
            blockTableId = parent.blockTableId;
            filename = parent.filename;
            Tx = parent.Tx;
            Space = parent.Space;
            DocId = parent.DocId;
            Layers = parent.Layers;
            Owner = owner;
        }
        public DrawingContext(Document doc, Transaction tx, Obj p)
        {
            Doc = doc;
            Db = doc.Database;
            layerTableId = Db.LayerTableId;
            blockTableId = Db.BlockTableId;
            filename = Db.Filename;
            Tx = tx;
            DocId = p.Str("document_id");
            string space = p.Str("space");
            ObjectId id;
            if (string.Equals(space, "Model", StringComparison.OrdinalIgnoreCase))
            {
                id = SymbolUtilityServices.GetBlockModelSpaceId(Db);
                Space = "Model";
            }
            else
            {
                var dict = Read<DBDictionary>(Db.LayoutDictionaryId);
                if (!dict.Contains(space))
                    throw new Fault("UNKNOWN_LAYOUT", "Layout does not exist: " + space);
                var layout = Read<Layout>(dict.GetAt(space));
                id = layout.BlockTableRecordId;
                Space = layout.LayoutName;
            }
            Owner = Read<BlockTableRecord>(id);
            Layers = Read<LayerTable>(Db.LayerTableId);
        }
        // GstarCAD 2026 can materialize a different managed Database for the same
        // native database. Use two native symbol-table identities within this command.
        public bool Matches(Document doc)
        {
            if (!ReferenceEquals(Doc, doc)) return false;
            var db = doc.Database;
            return db.LayerTableId == layerTableId && db.BlockTableId == blockTableId
                && string.Equals(filename, db.Filename, StringComparison.OrdinalIgnoreCase);
        }

        public T Read<T>(ObjectId id) where T : DBObject =>
            Tx.GetObject(id, OpenMode.ForRead) as T ?? throw new Fault("UNEXPECTED_TYPE", "Unexpected database object type.");
        public Obj Envelope() => new Obj { ["document_id"] = DocId, ["space"] = Space };
        public static string Hex(Handle h) => h.Value.ToString("X", CultureInfo.InvariantCulture);
        public static long HandleValue(string s)
        {
            if (s.Length > 16 || !long.TryParse(s, NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out long n) || n <= 0)
                throw Fault.Invalid("Expected a positive hexadecimal handle.");
            return n;
        }
        public Entity Find(long h)
        {
            if (!Db.TryGetObjectId(new Handle(h), out ObjectId id) || id.IsNull || !id.IsValid || id.IsErased || id.IsEffectivelyErased)
                return null;
            var entity = Tx.GetObject(id, OpenMode.ForRead) as Entity;
            return entity != null && entity.OwnerId == Owner.ObjectId ? entity : null;
        }
        public static void GuardAssociations(Entity entity)
        {
            using var links = entity.GetPersistentReactorIds();
            if (links != null && links.Count != 0)
                throw new Fault("PROTECTED_ASSOCIATION", "Resolve impacts on associated objects before editing.");
        }
        public LayerTableRecord Layer(string name)
        {
            if (LayerCache.TryGetValue(name, out LayerTableRecord layer))
                return layer;
            if (!Layers.Has(name))
                throw new Fault("UNKNOWN_LAYER", "Layer does not exist: " + name);
            layer = Read<LayerTableRecord>(Layers[name]);
            LayerCache.Add(name, layer);
            return layer;
        }
        public LayerTableRecord WritableLayer(string name)
        {
            var l = Layer(name);
            if (l.IsLocked || l.IsFrozen || l.IsOff || l.IsDependent || l.IsHidden)
                throw new Fault("PROTECTED_LAYER", "Locked, frozen, off, hidden or externally dependent layer: " + name);
            return l;
        }
        public static Obj DescribeLayer(LayerTableRecord layer)
        {
            var color = layer.Color;
            var obj = new Obj
            {
                ["name"] = layer.Name,
                ["handle"] = Hex(layer.Handle),
                ["locked"] = layer.IsLocked,
                ["off"] = layer.IsOff,
                ["frozen"] = layer.IsFrozen,
                ["hidden"] = layer.IsHidden,
                ["dependent"] = layer.IsDependent,
                ["plottable"] = layer.IsPlottable,
                ["color_index"] = (int)color.ColorIndex,
                ["color_method"] = color.ColorMethod.ToString(),
                ["lineweight"] = (int)layer.LineWeight,
                ["description"] = layer.Description ?? ""
            };
            if (color.IsByColor)
                obj["rgb"] = new int[] { color.Red, color.Green, color.Blue };
            return obj;
        }
        public Obj LayerList(Obj p)
        {
            p.Only("document_id", "space", "names", "limit", "offset");
            var names = p.Has("names") ? new HashSet<string>(p.Words("names", 2048), StringComparer.OrdinalIgnoreCase) : null;
            int offset = p.Int("offset", 0, int.MaxValue, 0), limit = p.Int("limit", 1, 4096, 500);
            int count = 0;
            var rows = new List<Obj>();
            foreach (ObjectId id in Layers)
            {
                var l = Read<LayerTableRecord>(id);
                if (names != null && !names.Contains(l.Name))
                    continue;
                if (count++ < offset || rows.Count >= limit)
                    continue;
                var entry = DescribeLayer(l);
                entry["current"] = id == Db.Clayer;
                entry["linetype"] = Read<LinetypeTableRecord>(l.LinetypeObjectId).Name;
                rows.Add(entry);
            }
            return new Obj
            {
                ["document_id"] = DocId,
                ["count"] = count,
                ["layers"] = rows,
                ["offset"] = offset,
                ["next_offset"] = count > offset + rows.Count ? (object)(offset + rows.Count) : null
            };
        }
    }

    internal static class Coordinates
    {
        public static double[] XYZ(Point3d p) => new[] { p.X, p.Y, p.Z };
        public static double[] XYZ(Vector3d p) => new[] { p.X, p.Y, p.Z };
        public static Point3d Point(object value, string field, double? explicitZ = null)
        {
            if (!(value is List<object> v) || (v.Count != 3 && (v.Count != 2 || !explicitZ.HasValue)))
                throw Fault.Invalid(field + " must be [x,y,z] in WCS (or [x,y] on an explicit polyline elevation).");
            return new Point3d(Obj.Number(v[0], field), Obj.Number(v[1], field), v.Count == 3 ? Obj.Number(v[2], field) : explicitZ.Value);
        }
        public static double[] Box(Obj p, string field)
        {
            var list = p.List(field, 4, 4);
            var a = list.Select(x => Obj.Number(x, field)).ToArray();
            if (a[0] > a[2] || a[1] > a[3])
                throw Fault.Invalid("bbox must be [minX,minY,maxX,maxY].");
            return a;
        }
    }
}

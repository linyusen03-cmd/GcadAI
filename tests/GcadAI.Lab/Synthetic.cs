using System.Security.Cryptography;
using System.Text.Json;
using Gssoft.Gscad.DatabaseServices;
using Gssoft.Gscad.Geometry;
using Document = Gssoft.Gscad.ApplicationServices.Document;
using App = Gssoft.Gscad.ApplicationServices.Core.Application;

namespace GcadAI.Lab;

public sealed partial class Entry
{
    private bool annotatedE;

    private static void AddLeafDimension(Database db, Transaction tx)
    {
        var table = (BlockTable)tx.GetObject(db.BlockTableId, OpenMode.ForRead);
        var inner = (BlockTableRecord)tx.GetObject(table["M24_INNER"], OpenMode.ForWrite);
        var style = (DimStyleTableRecord)tx.GetObject(db.Dimstyle, OpenMode.ForRead);
        Check(style.Name == "ISO-25" && !style.IsDependent && Math.Abs(style.Dimlfac - 1) < 1e-8 &&
              inner.Cast<ObjectId>().Count(id => !id.IsErased) == 2, "ANNOTATED_BASELINE");
        // No associative dependencies, object snaps or working-database switch.
        using var dim = new AlignedDimension();
        dim.SetDatabaseDefaults(db);
        dim.DimensionStyle = style.ObjectId;
        dim.XLine1Point = new Point3d(1, 0, 0);
        dim.XLine2Point = new Point3d(11, 0, 0);
        dim.DimLinePoint = new Point3d(6, -4, 0);
        dim.DimensionText = string.Empty;
        inner.AppendEntity(dim);
        tx.AddNewlyCreatedDBObject(dim, true);
        using var reactors = dim.GetPersistentReactorIds();
        Check(dim.OwnerId == inner.ObjectId && dim.DimensionStyle == style.ObjectId && !dim.HasFields &&
              (reactors == null || reactors.Count == 0), "ANNOTATED_ASSOCIATION");
    }

    private static void BuildBlocks(Database db, Transaction tr, BlockTableRecord model)
    {
        var table = (BlockTable)tr.GetObject(db.BlockTableId, OpenMode.ForWrite);
        void Define(BlockTableRecord block, string name)
        {
            block.Name = name;
            block.Units = UnitsValue.Millimeters;
            table.Add(block);
            tr.AddNewlyCreatedDBObject(block, true);
        }
        void Append(BlockTableRecord owner, Entity item)
        {
            item.SetDatabaseDefaults(db);
            owner.AppendEntity(item);
            tr.AddNewlyCreatedDBObject(item, true);
        }

        using var tagged = new BlockTableRecord();
        Define(tagged, "M24_TAGGED");
        using var edge = new Line(Point3d.Origin, new Point3d(40, 0, 0));
        Append(tagged, edge);
        using var id = new AttributeDefinition(new Point3d(0, 2, 0), "ID", "ID", "ID", db.Textstyle);
        using var keep = new AttributeDefinition(new Point3d(0, 8, 0), "KEEP", "KEEP", "KEEP", db.Textstyle);
        foreach (var attr in new[] { id, keep })
        {
            attr.Height = 3;
            attr.Constant = false;
            Append(tagged, attr);
        }
        for (int i = 0; i < 1000; i++)
        {
            var origin = new Point3d(100 * (i % 40), 30 * (i / 40), 0);
            using var block = new BlockReference(origin, tagged.ObjectId);
            Append(model, block);
            foreach (var def in new[] { id, keep })
            {
                using var attr = new AttributeReference();
                attr.SetAttributeFromBlock(def, block.BlockTransform);
                attr.TextString = FormattableString.Invariant($"{def.Tag}-{i + 1:0000}");
                block.AttributeCollection.AppendAttribute(attr);
                tr.AddNewlyCreatedDBObject(attr, true);
            }
        }

        using var inner = new BlockTableRecord();
        Define(inner, "M24_INNER");
        using var leaf = new Line(new Point3d(1, 2, 0), new Point3d(11, 2, 0));
        Append(inner, leaf);
        using var text = new DBText();
        text.SetDatabaseDefaults(db);
        text.TextStyleId = db.Textstyle;
        text.Position = new Point3d(2, 5, 0);
        text.Height = 2;
        text.TextString = "LEAF";
        inner.AppendEntity(text);
        tr.AddNewlyCreatedDBObject(text, true);
        using var outer = new BlockTableRecord();
        Define(outer, "M24_OUTER");
        using var child = new BlockReference(new Point3d(20, 10, 0), inner.ObjectId)
        {
            Rotation = Math.PI / 2,
            ScaleFactors = new Scale3d(2)
        };
        Append(outer, child);
        for (int i = 0; i < 2; i++)
        {
            using var root = new BlockReference(new Point3d(500 + i * 500, 1000, 0), outer.ObjectId)
            {
                Rotation = i == 0 ? Math.PI / 2 : Math.PI,
                ScaleFactors = new Scale3d(i == 0 ? 1.5 : 0.5)
            };
            Append(model, root);
        }
    }

    private static void BuildGrid(Database db, Transaction tr, BlockTableRecord model)
    {
        db.Insunits = UnitsValue.Meters;
        var origin = new Point3d(10, 20, 3);
        var x = Vector3d.YAxis;
        var y = -Vector3d.XAxis;
        var views = (ViewportTable)tr.GetObject(db.ViewportTableId, OpenMode.ForRead);
        var view = (ViewportTableRecord)tr.GetObject(views["*Active"], OpenMode.ForWrite);
        // Database.set_Ucs is an unimplemented stub in 26.2.0.1226. Persist an explicit
        // named UCS on both the new side database and its active viewport.
        var systems = (UcsTable)tr.GetObject(db.UcsTableId, OpenMode.ForWrite);
        using var ucs = new UcsTableRecord { Name = "M2_GRID_UCS", Origin = origin, XAxis = x, YAxis = y };
        var ucsId = systems.Add(ucs);
        tr.AddNewlyCreatedDBObject(ucs, true);
        view.SetUcs(ucsId);
        view.UcsSavedWithViewport = true;
        db.Ucsname = ucsId;
        for (int j = 0; j < 100; j++)
            for (int i = 0; i < 100; i++)
            {
                using var line = new Line(new Point3d(i, j, 0), new Point3d(i + 0.75, j + 0.25, 0));
                line.SetDatabaseDefaults(db);
                model.AppendEntity(line);
                tr.AddNewlyCreatedDBObject(line, true);
            }
    }

    private object Audit(Document doc, string alias, bool detailed)
    {
        var db = doc.Database;
        int dbmod = Sys("DBMOD");
        Check(db.TransactionManager.NumberOfActiveTransactions == 0, "TRANSACTION");
        var rows = new List<object>();
        var paths = new List<object>();
        var samples = new List<object>();
        string currentLayer;
        int count = 0;
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        using (var tr = db.TransactionManager.StartTransaction())
        {
            currentLayer = ((LayerTableRecord)tr.GetObject(db.Clayer, OpenMode.ForRead)).Name;
            var model = (BlockTableRecord)tr.GetObject(SymbolUtilityServices.GetBlockModelSpaceId(db), OpenMode.ForRead);
            foreach (ObjectId id in model)
            {
                if (id.IsErased) continue;
                Check(++count <= (alias == "E" ? 1100 : 10100), "AUDIT_LIMIT");
                var e = (Entity)tr.GetObject(id, OpenMode.ForRead);
                object item;
                if (alias == "E" && e is BlockReference block)
                {
                    var def = (BlockTableRecord)tr.GetObject(block.BlockTableRecord, OpenMode.ForRead);
                    if (def.Name == "M24_TAGGED")
                    {
                        item = AttributeRow(tr, block, def);
                        rows.Add(item);
                    }
                    else
                    {
                        Check(paths.Count < 4, "PATH_LIMIT");
                        item = Nested(tr, block, def);
                        paths.Add(item);
                    }
                }
                else if (alias == "F" && e is Line line)
                    item = new
                    {
                        handle = line.Handle.ToString(),
                        layer = line.Layer,
                        start = line.StartPoint.ToArray(),
                        end = line.EndPoint.ToArray()
                    };
                else throw new InvalidDataException("UNEXPECTED_ENTITY");
                hash.AppendData(JsonSerializer.SerializeToUtf8Bytes(item));
                if (samples.Count < 3 || count == 10000) samples.Add(item);
            }
            tr.Commit();
        }
        var ucs = doc.Editor.CurrentUserCoordinateSystem.ToArray();
        Check(Sys("DBMOD") == dbmod && ReferenceEquals(doc, App.DocumentManager.MdiActiveDocument) &&
              Paths.Equals(doc.Name, db.Filename), "CHANGED");
        return new
        {
            path = db.Filename,
            readOnly = doc.IsReadOnly,
            dbmod,
            currentLayer,
            count,
            unit = db.Insunits.ToString(),
            ucs,
            attributeCount = rows.Count,
            pathCount = paths.Count,
            digest = Convert.ToHexString(hash.GetHashAndReset()),
            samples,
            paths,
            rows = detailed ? rows : null
        };
    }

    private static object AttributeRow(Transaction tr, BlockReference block, BlockTableRecord def)
    {
        var attrs = new Dictionary<string, AttributeReference>(StringComparer.Ordinal);
        foreach (ObjectId id in block.AttributeCollection)
        {
            var a = (AttributeReference)tr.GetObject(id, OpenMode.ForRead);
            Check(a.Tag is "ID" or "KEEP" && attrs.TryAdd(a.Tag, a), "ATTRIBUTE");
        }
        Check(attrs.Count == 2, "ATTRIBUTE_MISSING");
        return new
        {
            handle = block.Handle.ToString(),
            name = def.Name,
            definition = def.Handle.ToString(),
            position = block.Position.ToArray(),
            layer = block.Layer,
            id = attrs["ID"].TextString,
            keep = attrs["KEEP"].TextString,
            idHandle = attrs["ID"].Handle.ToString(),
            keepHandle = attrs["KEEP"].Handle.ToString()
        };
    }

    private object Nested(Transaction tr, BlockReference root, BlockTableRecord outer)
    {
        var children = outer.Cast<ObjectId>().Where(id => !id.IsErased).Take(2).ToArray();
        Check(children.Length == 1, "NESTED_COUNT");
        var child = (BlockReference)tr.GetObject(children[0], OpenMode.ForRead);
        var inner = (BlockTableRecord)tr.GetObject(child.BlockTableRecord, OpenMode.ForRead);
        var members = new List<object>();
        int dimensionCount = 0;
        // Apply each transform separately, from the leaf towards the root.
        double[] World(Point3d p) => p.TransformBy(child.BlockTransform).TransformBy(root.BlockTransform).ToArray();
        foreach (ObjectId id in inner)
        {
            if (id.IsErased) continue;
            Check(members.Count < 16, "LEAF_LIMIT");
            var e = (Entity)tr.GetObject(id, OpenMode.ForRead);
            string handle = e.Handle.ToString();
            if (e is AlignedDimension dim)
            {
                Check(annotatedE && ++dimensionCount == 1, "UNEXPECTED_DIMENSION");
                using var reactors = dim.GetPersistentReactorIds();
                Check(!dim.HasFields && (reactors == null || reactors.Count == 0), "ANNOTATED_ASSOCIATION");
                members.Add(new
                {
                    handle,
                    type = "AlignedDimension",
                    layer = dim.Layer,
                    start = dim.XLine1Point.ToArray(),
                    end = dim.XLine2Point.ToArray(),
                    dimLinePoint = dim.DimLinePoint.ToArray(),
                    measurement = dim.Measurement,
                    style = dim.DimensionStyleName,
                    scale = dim.Dimscale,
                    factor = dim.Dimlfac,
                    text = dim.DimensionText,
                    wcsStart = World(dim.XLine1Point),
                    wcsEnd = World(dim.XLine2Point),
                    wcsDimLinePoint = World(dim.DimLinePoint)
                });
                continue;
            }
            members.Add(e switch
            {
                Line line => new
                {
                    handle,
                    type = "Line",
                    start = line.StartPoint.ToArray(),
                    end = line.EndPoint.ToArray(),
                    wcsStart = World(line.StartPoint),
                    wcsEnd = World(line.EndPoint)
                },
                DBText text => new
                {
                    handle,
                    type = "Text",
                    text = text.TextString,
                    position = text.Position.ToArray(),
                    wcsPosition = World(text.Position)
                },
                _ => throw new InvalidDataException("LEAF_TYPE")
            });
        }
        Check(!annotatedE || (dimensionCount == 1 && members.Count == 3), "ANNOTATED_COUNT");
        return new
        {
            path = new[] { root.Handle.ToString(), child.Handle.ToString() },
            names = new[] { outer.Name, inner.Name },
            definitions = new[] { outer.Handle.ToString(), inner.Handle.ToString() },
            transforms = new[] { root.BlockTransform.ToArray(), child.BlockTransform.ToArray() },
            position = root.Position.ToArray(),
            members
        };
    }
}

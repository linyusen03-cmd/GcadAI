using Gssoft.Gscad.ApplicationServices;
using Gssoft.Gscad.DatabaseServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace GcadAI.Lab;

public sealed partial class Entry
{
    private object TrialOverview(Document doc, string alias)
    {
        if (alias is "E" or "F") return Audit(doc, alias, false);
        var run = Directory.GetParent(folder)!.Name;
        var blocks = run.StartsWith("m3assets", StringComparison.Ordinal);
        var circles = alias == "B" && run.StartsWith("m3large", StringComparison.Ordinal);
        if (!circles && (alias != "A" || !(blocks || run.StartsWith("m3bench", StringComparison.Ordinal))))
            return Inspect(doc, null);
        var db = doc.Database;
        if (circles)
        {
            Check(doc.IsActive && !doc.IsReadOnly && Paths.Equals(doc.Name, fixtures["B"]) &&
                Paths.Equals(doc.Name, db.Filename) && Sys("CMDACTIVE") == 0 && db.Insunits == UnitsValue.Millimeters,
                "WRONG_GRID_B");
            Verify(fixtures["B"]);
        }
        else RequireA(doc, db);
        Check(db.TileMode && db.TransactionManager.NumberOfActiveTransactions == 0, "BENCH_SCOPE");
        int count = 0, mark = Sys("DBMOD");
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        using var tx = db.TransactionManager.StartTransaction();
        var space = (BlockTableRecord)tx.GetObject(SymbolUtilityServices.GetBlockModelSpaceId(db), OpenMode.ForRead);
        foreach (ObjectId id in space)
        {
            if (id.IsNull || id.IsErased) continue;
            var item = (Entity)tx.GetObject(id, OpenMode.ForRead);
            Check(++count <= (blocks ? 1005 : 100000) && item.Visible && item.OwnerId == space.ObjectId &&
                (circles ? (item is Line { Layer: "M2_B" } or Circle { Layer: "0" })
                    : blocks ? item.Layer == "0" && (item is Line or DBText or Polyline or BlockReference { Name: "M3_P0_ASSET" })
                    : item.Layer == "M36_BENCH_" + run || (item.Layer == "0" && item is Line)), "BENCH_TARGET");
            hash.AppendData(JsonSerializer.SerializeToUtf8Bytes(new
            {
                handle = item.Handle.ToString(), item.Layer, item.ColorIndex, item.Linetype, item.LineWeight
            }));
            switch (item)
            {
                case Circle circle when circles:
                    hash.AppendData(JsonSerializer.SerializeToUtf8Bytes(new
                    {
                        center = circle.Center.ToArray(), circle.Radius, normal = circle.Normal.ToArray(), circle.Thickness
                    }));
                    break;
                case Line line:
                    hash.AppendData(JsonSerializer.SerializeToUtf8Bytes(new[] { line.StartPoint.ToArray(), line.EndPoint.ToArray() }));
                    break;
                case Polyline line when blocks && line.NumberOfVertices == 3 && !line.Closed:
                    for (int i = 0; i < 3; i++)
                        hash.AppendData(JsonSerializer.SerializeToUtf8Bytes(new
                        {
                            point = line.GetPoint3dAt(i).ToArray(), bulge = line.GetBulgeAt(i),
                            start = line.GetStartWidthAt(i), end = line.GetEndWidthAt(i)
                        }));
                    break;
                case DBText text:
                    hash.AppendData(JsonSerializer.SerializeToUtf8Bytes(new { text.TextString, pos = text.Position.ToArray(), text.Height }));
                    break;
                case BlockReference block when block.GetType() == typeof(BlockReference):
                    hash.AppendData(JsonSerializer.SerializeToUtf8Bytes(new { block.Name, at = block.BlockTransform.ToArray() }));
                    foreach (ObjectId att in block.AttributeCollection)
                    {
                        var a = (AttributeReference)tx.GetObject(att, OpenMode.ForRead);
                        hash.AppendData(JsonSerializer.SerializeToUtf8Bytes(new { a.Tag, a.TextString, pos = a.Position.ToArray() }));
                    }
                    break;
                default: throw new InvalidDataException("BENCH_FOREIGN");
            }
        }
        var currentLayer = ((LayerTableRecord)tx.GetObject(db.Clayer, OpenMode.ForRead)).Name;
        tx.Commit();
        Check(mark == Sys("DBMOD"), "BENCH_CHANGED");
        if (circles && count == 1) return Inspect(doc, null);
        return new { path = db.Filename, readOnly = doc.IsReadOnly, dbmod = mark, currentLayer, count,
            entities = count == 0 ? Array.Empty<object>() : null,
            digest = Convert.ToHexString(hash.GetHashAndReset()) };
    }
}

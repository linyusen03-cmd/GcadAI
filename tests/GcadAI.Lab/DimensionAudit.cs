using Gssoft.Gscad.DatabaseServices;
using Document = Gssoft.Gscad.ApplicationServices.Document;

namespace GcadAI.Lab;

public sealed partial class Entry
{
    private bool repairedOutsideLab;

    // Step 3 links the dimension to the wrong line. A product repair must have
    // switched both points to the target, without the Lab's extra near-line edit.
    private object DimensionRepaired(Document doc)
    {
        RequireA(doc, doc.Database);
        Check(ReferenceEquals(doc, dimOwner) && queuedDim == null && !dimInside && !repairedOutsideLab
              && dimError == null && dimStep == 3, "DIM_REPAIR_STAGE");
        DimCheck(doc, repaired: true);
        repairedOutsideLab = true;
        dimStep = 6;
        return DimensionAudit(doc);
    }

    // Deliberately independent of DimCheck: read back a product-side repair or
    // partial failure even when it diverged from the nine-step Lab sequence.
    private object DimensionAudit(Document doc)
    {
        var db = doc.Database;
        RequireA(doc, db);
        Check(ReferenceEquals(doc, dimOwner) && queuedDim == null && !dimInside && db.TileMode
              && dimIds.Length == 3 && db.TransactionManager.NumberOfActiveTransactions == 0, "DIM_AUDIT");
        int before = Sys("DBMOD");
        var rows = new List<object>();
        using (var tx = db.TransactionManager.StartTransaction())
        {
            var model = (BlockTableRecord)tx.GetObject(SymbolUtilityServices.GetBlockModelSpaceId(db), OpenMode.ForRead);
            Check(model.Cast<ObjectId>().Where(id => !id.IsErased).Take(4).ToHashSet().SetEquals(dimIds),
                "DIM_AUDIT_SET");
            static object Identity(ObjectId id) => new
            {
                handle = id.Handle.ToString(),
                name = id.ObjectClass.Name,
                dxf = id.ObjectClass.DxfName
            };
            foreach (var id in dimIds)
            {
                var entity = (Entity)tx.GetObject(id, OpenMode.ForRead);
                using var reactors = entity.GetPersistentReactorIds();
                using var xdata = entity.XData;
                var dictionary = new Dictionary<string, object>();
                if (!entity.ExtensionDictionary.IsNull)
                {
                    var extension = (DBDictionary)tx.GetObject(entity.ExtensionDictionary, OpenMode.ForRead);
                    foreach (DBDictionaryEntry item in extension) dictionary.Add(item.Key, Identity(item.Value));
                }
                rows.Add(new
                {
                    entity = Identity(id),
                    extension = entity.ExtensionDictionary.IsNull ? null : entity.ExtensionDictionary.Handle.ToString(),
                    dictionary,
                    reactors = reactors?.Cast<ObjectId>().Select(Identity).ToArray() ?? [],
                    xdata = xdata?.AsArray().Where(v => v.TypeCode == 1001).Select(v => v.Value.ToString()).ToArray() ?? [],
                    fields = entity.HasFields
                });
            }
            tx.Abort();
        }
        var state = Inspect(doc, null);
        RequireA(doc, db);
        Check(Sys("DBMOD") == before, "DIM_AUDIT_CHANGED");
        return new { stage = dimStep, rows, state };
    }
}

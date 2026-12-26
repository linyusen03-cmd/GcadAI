using Gssoft.Gscad.Colors;
using Gssoft.Gscad.DatabaseServices;
using static GcadAI.Operations.DrawingContext;

namespace GcadAI.Operations;

// Separate layer creation needs no temporary entities, current-layer change or symbol deletion.
internal sealed class LayerBatch : IWriteBatch
{
    private readonly List<Obj> specs = [];
    private readonly List<long> handles = [];
    public int Count => specs.Count;
    public int AffectedCount => Count;

    internal LayerBatch(DrawingContext c, Obj p)
    {
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var row in p.Objects("new_layers", 1, 64))
        {
            row.Only("name", "color_index", "linetype", "lineweight", "plottable", "description");
            string name = ValidateName(row.Str("name", null, 255));
            if (!seen.Add(name) || c.Layers.Has(name)) throw new Fault("LAYER_EXISTS", name);
            var weight = (LineWeight)row.Int("lineweight", -3, 211, -3);
            if (!Enum.IsDefined(weight) || (int)weight is -1 or -2) throw Fault.Invalid("Invalid layer lineweight.");
            specs.Add(new Obj
            {
                ["name"] = name,
                ["color_index"] = row.Int("color_index", 1, 255, 7),
                ["linetype"] = LocalType(c, row.Str("linetype", "Continuous")).Name,
                ["lineweight"] = (int)weight,
                ["plottable"] = row.Bool("plottable", true),
                ["description"] = row.Str("description", "", 255, true)
            });
        }
    }

    internal static string ValidateName(string name)
    {
        if (name != name.Trim() || name.Any(char.IsControl) || name.StartsWith('*') || name.Contains('|'))
            throw Fault.Invalid("Invalid local symbol name.");
        try { SymbolUtilityServices.ValidateSymbolName(name, false); }
        catch (Gssoft.Gscad.Runtime.Exception) { throw Fault.Invalid("Invalid local symbol name."); }
        return name;
    }

    private static LinetypeTableRecord LocalType(DrawingContext c, string name)
    {
        var table = c.Read<LinetypeTable>(c.Db.LinetypeTableId);
        if (!table.Has(name) || name.Equals("ByLayer", StringComparison.OrdinalIgnoreCase) ||
            name.Equals("ByBlock", StringComparison.OrdinalIgnoreCase))
            throw Fault.Invalid("Expected a loaded, explicit linetype.");
        var lt = c.Read<LinetypeTableRecord>(table[name]);
        if (lt.IsDependent) throw Fault.Invalid("Only local linetypes are allowed.");
        return lt;
    }

    public void Apply(DrawingContext c)
    {
        var table = (LayerTable)c.Tx.GetObject(c.Layers.ObjectId, OpenMode.ForWrite);
        foreach (var spec in specs)
        {
            var layer = new LayerTableRecord();
            try
            {
                layer.Name = (string)spec["name"];
                layer.Color = Color.FromColorIndex(ColorMethod.ByAci, (short)(int)spec["color_index"]);
                layer.IsPlottable = (bool)spec["plottable"];
                layer.LineWeight = (LineWeight)(int)spec["lineweight"];
                layer.Description = (string)spec["description"];
                layer.LinetypeObjectId = LocalType(c, (string)spec["linetype"]).ObjectId;
                table.Add(layer);
                c.Tx.AddNewlyCreatedDBObject(layer, true);
                handles.Add(layer.Handle.Value);
            }
            finally { if (layer.ObjectId.IsNull) layer.Dispose(); }
        }
    }
    public void Check(DrawingContext c)
    {
        if (handles.Count != Count) throw new Fault("VERIFY_FAILED", "Layer count mismatch.");
        for (int i = 0; i < Count; i++)
        {
            var spec = specs[i];
            var layer = c.WritableLayer((string)spec["name"]);
            var actual = DescribeLayer(layer);
            actual["description"] ??= "";
            actual["linetype"] = c.Read<LinetypeTableRecord>(layer.LinetypeObjectId).Name;
            if (layer.Handle.Value != handles[i] || Verification.Difference(spec, actual, 0) != null)
                throw new Fault("VERIFY_FAILED", "Layer mismatch: " + layer.Name);
        }
    }

    public bool Restored(DrawingContext c) =>
        specs.All(x => !c.Layers.Has((string)x["name"])) && handles.All(h => !Exists(c, h));

    internal static bool Exists(DrawingContext c, long h) => c.Db.TryGetObjectId(new Handle(h), out var id) &&
        !id.IsNull && id.IsValid && !id.IsErased && !id.IsEffectivelyErased;

    public Obj Preview(DrawingContext c) => Result(c.DocId, c.Space, null);
    public Obj Receipt(string token, string space, string plan) => Result(token, space, plan);

    private Obj Result(string token, string space, string? plan)
    {
        var result = new Obj
        {
            ["document_id"] = token,
            ["space"] = space,
            ["count"] = Count,
            ["dry_run"] = plan == null,
            ["committed"] = plan != null,
            ["layers"] = specs,
            ["new_layers"] = specs.Select(s => (string)s["name"]).ToArray(),
            ["handles"] = Array.Empty<string>(),
            ["layer_handles"] = handles.Select(h => h.ToString("X")).ToArray()
        };
        if (plan != null) result["plan_id"] = plan;
        return result;
    }
}

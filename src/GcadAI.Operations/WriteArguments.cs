using System.Text.Json;
using GcadAI.Protocol;

namespace GcadAI.Operations;

// Count across the whole transaction. An explicit rejection preserves atomicity
// and prevents a large undo record from being created in the first place.
internal sealed class BlockBudget
{
    private int references, attributes;

    internal void Include(int count, int attributeCount)
    {
        if (count < 0 || attributeCount < 0 || count > BlockLimits.References - references ||
            attributeCount > BlockLimits.Attributes - attributes)
            throw new Fault("BATCH_LIMIT", $"每笔事务最多处理 {BlockLimits.References} 个块参照、" +
                $"{BlockLimits.Attributes} 个属性。整批未执行，请重新核对范围，不会自动拆分。");
        references += count;
        attributes += attributeCount;
    }
}

// The outer endpoint owns process/document binding, permissions and plan lifetime.
// This layer takes a private value copy and only accepts concrete, pinned arguments.
internal static class WriteArguments
{
    internal const string Create = "create_entities_batch", Update = "update_entities_batch";
    internal static int ArrayCount(Obj item)
    {
        int items = item.Str("op") == "array_rect"
            ? item.Int("rows", 1, 10000) * item.Int("columns", 1, 10000)
            : item.Int("count", 2, 10000);
        int targets = item.List("targets", 1, 10000).Count;
        if (items < 2 || (long)items * targets > 10000)
            throw new Fault("BATCH_LIMIT", "An array needs at least two items and at most 10000 sources plus results.");
        return items;
    }

    internal static Obj Parse(string method, JsonElement args)
    {
        Obj p = Json.Import(args);
        p.Str("document_id");
        p.Str("space");
        p.Int("expected_insunits", 1, 255);
        if (p.Get("if_revision") is not long revision || revision < 0)
            throw Fault.Invalid("Specify the source drawing revision as an integer.");
        switch (method)
        {
            case "isolate_block":
                p.Only("document_id", "space", "expected_insunits", "if_revision", "path", "impact_etag", "new_names", "updates");
                string[] names = p.Words("new_names", 8);
                if (names.Length != p.Words("path", 8).Length || names.Distinct(StringComparer.OrdinalIgnoreCase).Count() != names.Length)
                    throw Fault.Invalid("Provide one distinct block name per path level.");
                p.Str("impact_etag", null, 64);
                foreach (var item in p.Objects("updates", 1, 1000))
                {
                    var set = item.Map("set");
                    if (set.Has("style_from")) throw Fault.Invalid("Use explicit local styles for cloned members.");
                    Angles.Import(set);
                }
                break;
            case LayerChanges.Method:
                LayerChanges.Validate(p);
                break;
            case "create_layers_batch":
                p.Only("document_id", "space", "expected_insunits", "if_revision", "new_layers");
                p.Objects("new_layers", 1, 64);
                break;
            case Create:
                p.Only("document_id", "space", "expected_insunits", "if_revision", "new_layers", "entities");
                var blocks = new BlockBudget();
                foreach (Obj item in p.Objects("entities"))
                {
                    if (item.Str("type").ToUpperInvariant() is "BLOCKREFERENCE" or "INSERT")
                        blocks.Include(1, item.Has("attributes") ? item.Map("attributes").Count : 0);
                    Angles.Import(item);
                }
                break;
            case Update when p.Has("operations"):
                p.Only("document_id", "space", "expected_insunits", "if_revision", "operations");
                foreach (Obj item in p.Objects("operations", 1, 256))
                {
                    if (item.Str("op") is not ("move" or "copy" or "rotate" or "mirror" or "scale" or
                        "array_rect" or "array_polar" or "offset" or "trim" or "extend"))
                        throw new Fault("UNSUPPORTED_OPERATION", "This operation is not available.");
                    if (item.Str("op") is "array_rect" or "array_polar") ArrayCount(item);
                    Angles.Import(item);
                }
                break;
            case Update:
                p.Only("document_id", "space", "expected_insunits", "if_revision", "new_layers", "updates");
                foreach (Obj item in p.Objects("updates", 1, 10000)) Angles.Import(item.Map("set"));
                break;
            default: throw new Fault("METHOD_NOT_FOUND", "Unknown write method.");
        }
        return p;
    }
}

// Pure request checks also used by offline tests. The live table is compared again
// in the bound transaction; caller-supplied protection flags never grant access.
internal static class LayerChanges
{
    internal const string Method = "update_layers_batch";
    internal static void Validate(Obj p)
    {
        p.Only("document_id", "space", "expected_insunits", "if_revision", "layer_updates");
        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var handles = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var row in p.Objects("layer_updates", 1, 64))
        {
            row.Only("handle", "name", "before", "set");
            string handle = row.Str("handle", null, 16), name = row.Str("name", null, 255);
            if (!long.TryParse(handle, System.Globalization.NumberStyles.AllowHexSpecifier,
                System.Globalization.CultureInfo.InvariantCulture, out long id) || id <= 0 ||
                handle != id.ToString("X") || !handles.Add(handle) || !names.Add(name))
                throw Fault.Invalid("Use unique layer names and canonical hexadecimal handles.");
            var before = row.Map("before");
            before.Only("name", "handle", "locked", "off", "frozen", "hidden", "dependent", "plottable",
                "color_index", "color_method", "lineweight", "description", "rgb", "current", "linetype");
            if (before.Str("name") != name || before.Str("handle") != handle)
                throw new Fault("STALE_LAYER", "Layer identity differs from the supplied snapshot.");
            foreach (var field in new[] { "locked", "off", "frozen", "hidden", "dependent", "current", "plottable" })
                if (before.Get(field) is not bool) throw Fault.Invalid("Missing boolean layer field: " + field);
            before.Int("color_index", short.MinValue, short.MaxValue);
            before.Int("lineweight", -3, 211);
            before.Str("color_method");
            before.Str("linetype");
            before.Str("description", null, 32767, true);
            Guard(before);
            var set = row.Map("set");
            set.Only("color_index", "linetype", "lineweight", "plottable", "off");
            if (set.Count == 0) throw Fault.Invalid("Empty layer change.");
            if (set.Has("off") && set.Count != 1)
                throw Fault.Invalid("Change layer visibility separately from style or plotting.");
            if (before.Bool("off") && !(set.Has("off") && !set.Bool("off")))
                throw new Fault("PROTECTED_LAYER", "An off layer may only be turned on explicitly.");
            if (set.Has("color_index")) set.Int("color_index", 1, 255);
            if (set.Has("linetype"))
            {
                var type = set.Str("linetype", null, 255);
                if (type.Equals("ByLayer", StringComparison.OrdinalIgnoreCase) ||
                    type.Equals("ByBlock", StringComparison.OrdinalIgnoreCase) || type.Contains('|'))
                    throw Fault.Invalid("The layer requires an explicit, local linetype.");
            }
            if (set.Has("lineweight") && set.Int("lineweight", -3, 211) is -1 or -2)
                throw Fault.Invalid("Invalid layer lineweight.");
            if (set.Has("plottable")) set.Bool("plottable");
            if (set.Has("off")) set.Bool("off");
        }
    }

    internal static void Guard(Obj row)
    {
        var name = row.Str("name");
        if (name == "0" || name.Equals("Defpoints", StringComparison.OrdinalIgnoreCase) ||
            name.StartsWith('*') || name.Contains('|') || row.Bool("current") || row.Bool("locked") ||
            row.Bool("hidden") || row.Bool("frozen") || row.Bool("dependent"))
            throw new Fault("PROTECTED_LAYER", "Protected or current layer: " + name);
    }

    internal static Obj Expect(Obj actual, Obj row)
    {
        Guard(actual);
        if (actual.Digest() != row.Map("before").Digest())
            throw new Fault("STALE_LAYER", "The live layer differs from its complete snapshot.");
        var result = new Obj(actual);
        foreach (var (k, v) in row.Map("set")) result[k] = v;
        if (row.Map("set").Has("color_index"))
        {
            result["color_method"] = "ByAci";
            result.Remove("rgb");
        }
        if (result.Digest() == actual.Digest()) throw Fault.Invalid("The layer change has no effect.");
        return result;
    }
}

using System.Text.Json;

namespace GcadAI.Operations;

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
            case "create_layers_batch":
                p.Only("document_id", "space", "expected_insunits", "if_revision", "new_layers");
                p.Objects("new_layers", 1, 64);
                break;
            case Create:
                p.Only("document_id", "space", "expected_insunits", "if_revision", "new_layers", "entities");
                foreach (Obj item in p.Objects("entities")) Angles.Import(item);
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

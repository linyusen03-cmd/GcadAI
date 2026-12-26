using Gssoft.Gscad.DatabaseServices;
using static GcadAI.Operations.DrawingContext;

namespace GcadAI.Operations;

internal static partial class Writer
{
    private static void MatchStyle(DrawingContext c, Obj s, string kind)
    {
        var source = s.Map("style_from");
        source.Only("handle", "etag");
        long h = HandleValue(source.Str("handle"));
        var entity = c.Find(h) ?? throw new Fault("NOT_FOUND", "Missing style sample.");
        if (Snapshot.Kind(entity) != kind || entity.IsAProxy)
            throw Fault.Invalid("The style sample must be a local entity of the same type.");
        if (entity is BlockReference b && entity is not Table) GuardBlock(c, b);
        var tag = source.Str("etag", null, 64);
        if ((string)Snapshot.EntityData(c, entity)["etag"] != tag)
            throw new Fault("STALE_ENTITY", "Style sample changed.");
        if (entity.Color.IsByColor && !s.Has("color_index"))
            throw Fault.Invalid("Specify an explicit color_index for a true-color sample.");
        c.StyleSources[h] = tag;
        s.Remove("style_from");
        s.TryAdd("layer", entity.Layer);
        s.TryAdd("color_index", (int)entity.ColorIndex);
        s.TryAdd("lineweight", (int)entity.LineWeight);
        s.TryAdd("linetype", entity.Linetype);
        s.TryAdd("linetype_scale", entity.LinetypeScale);
        if (entity is DBText text) s.TryAdd("text_style", text.TextStyleName);
        if (entity is MText multi) s.TryAdd("text_style", multi.TextStyleName);
        if (entity is Dimension dim) s.TryAdd("dim_style", dim.DimensionStyleName);
        if (entity is Leader leader) s.TryAdd("dim_style", leader.DimensionStyleName);
    }
}

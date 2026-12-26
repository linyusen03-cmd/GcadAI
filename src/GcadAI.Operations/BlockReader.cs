using Gssoft.Gscad.DatabaseServices;
using Gssoft.Gscad.Geometry;
using static GcadAI.Operations.DrawingContext;

namespace GcadAI.Operations;

// One explicit path at a time. Coordinates are transformed as points, not as scalars.
// Nonuniform scaling may turn a circle into an ellipse. Never reuse its local radius in WCS.
internal static class BlockReader
{
    private static readonly string[] PointKeys =
    [
        "position", "alignment_point", "center", "start", "end", "chord", "far_chord", "leader_end",
        "origin", "arc_point", "second_start", "second_end", "text_position", "dim_line_point"
    ];

    internal static void GuardReference(DrawingContext c, BlockReference block)
    {
        if (block.GetType() != typeof(BlockReference) || block.IsDynamicBlock || block.IsAProxy ||
            (!block.ExtensionDictionary.IsNull && c.Read<DBDictionary>(block.ExtensionDictionary).Contains("ACAD_FILTER")))
            throw new Fault("PROTECTED_BLOCK", "Expected an ordinary, unclipped static reference.");
    }

    internal static Obj Read(DrawingContext c, Obj p)
    {
        p.Only("document_id", "space", "path", "fields", "limit", "offset", "include_impact");
        if (p.Has("fields") && p.Words("fields", 80).Contains("geometry"))
            throw Fault.Invalid("Use query_entities for top-level WCS curve traces.");
        var path = p.Words("path", 8).Select(HandleValue).ToArray();
        int limit = p.Int("limit", 1, 500, 100), offset = p.Int("offset", 0, int.MaxValue, 0);
        var projection = new Projection(p);
        var transform = Matrix3d.Identity;
        var resolved = new BlockPath(c, path);
        var owner = resolved.Definitions[^1];
        var steps = new List<Obj>();
        foreach (var (block, current) in resolved.References.Zip(resolved.Definitions))
        {
            transform *= block.BlockTransform;
            steps.Add(new Obj
            {
                ["reference"] = Hex(block.Handle),
                ["definition"] = Hex(current.Handle),
                ["name"] = current.Name,
                ["to_parent"] = block.BlockTransform.ToArray(),
                ["to_wcs"] = transform.ToArray(),
                ["etag"] = Snapshot.EntityData(c, block)["etag"]
            });
        }
        var rows = new List<Obj>();
        int count = 0;
        foreach (ObjectId id in owner)
        {
            if (id.IsNull || id.IsErased) continue;
            if (++count > 100000) throw new Fault("SCAN_LIMIT", "Block exceeds 100000 members.");
            if (count <= offset || rows.Count >= limit) continue;
            var local = projection.Read(c, c.Read<Entity>(id));
            var wcs = new Obj();
            double[] ConvertPoint(double[] point) =>
                Coordinates.XYZ(new Point3d(point[0], point[1], point[2]).TransformBy(transform));
            foreach (var key in PointKeys)
                if (local.Get(key) is double[] pt) wcs[key] = ConvertPoint(pt);
            if (local.Get("vertices") is double[][] points) wcs["vertices"] = points.Select(ConvertPoint).ToArray();
            if (local.Get("attributes") is List<Obj> attrs)
                wcs["attributes"] = attrs.Select(a => new Obj
                { ["handle"] = a["handle"], ["position"] = ConvertPoint((double[])a["position"]) }).ToArray();
            rows.Add(new Obj { ["local"] = local, ["wcs_points"] = wcs });
        }
        var result = new Obj
        {
            ["path"] = steps,
            ["definition"] = Hex(owner.Handle),
            ["count"] = count,
            ["offset"] = offset,
            ["next_offset"] = count > offset + rows.Count ? (object)(offset + rows.Count) : null!,
            ["members"] = rows
        };
        if (p.Bool("include_impact"))
        {
            var impact = new BlockImpact(c, resolved);
            result["impact"] = impact.Summary;
            result["impact_etag"] = impact.Digest;
        }
        return result;
    }
}

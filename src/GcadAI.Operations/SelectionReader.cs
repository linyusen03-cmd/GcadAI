using Gssoft.Gscad.DatabaseServices;
using Gssoft.Gscad.Geometry;
using Gssoft.Gscad.EditorInput;
using static GcadAI.Operations.DrawingContext;

namespace GcadAI.Operations;

internal static class SelectionReader
{
    internal static Obj Implied(DrawingContext c, Obj p)
    {
        p.Only("document_id", "space", "fields", "table_range", "limit", "offset", "chord_tolerance", "selection_id");
        var result = c.Doc.Editor.SelectImplied();
        if (result.Status is not (PromptStatus.OK or PromptStatus.None or PromptStatus.Error))
            throw new Fault("SELECTION_FAILED", result.Status.ToString());
        using var set = result.Value;
        if ((result.Status == PromptStatus.OK) != (set != null))
            throw new Fault("SELECTION_FAILED", "Inconsistent native selection status.");
        if (set?.Count > 250000) throw new Fault("SELECTION_LIMIT", "Maximum selection is 250000 entities.");
        ObjectId[] ids = set?.GetObjectIds() ?? [];
        if (ids.Length != (set?.Count ?? 0) || ids.Any(id => id.IsNull || !id.IsValid || id.IsErased))
            throw new Fault("STALE_SELECTION", "An object in the selection has expired.");
        int offset = p.Int("offset", 0, int.MaxValue, 0), limit = p.Int("limit", 1, 5000, 200);
        var rows = new List<Obj>();
        var proj = new Projection(p);
        var stamp = c.Envelope();
        stamp["handles"] = ids.Select(id => Hex(id.Handle)).ToArray();
        string digest = stamp.Digest();
        if ((offset != 0 || p.Has("selection_id")) && digest != p.Str("selection_id", null, 64))
            throw new Fault("STALE_SELECTION", "Selection changed during paging.");
        for (int i = offset; i < ids.Length && rows.Count < limit; i++)
        {
            var e = c.Read<Entity>(ids[i]);
            if (e.OwnerId != c.Owner.ObjectId)
                throw new Fault("WRONG_SPACE", "Selected reference is not in the requested space.");
            rows.Add(proj.Read(c, e));
        }
        return new Obj
        {
            ["selection_id"] = digest,
            ["selection_status"] = result.Status.ToString(),
            ["count"] = ids.Length,
            ["entities"] = rows,
            ["offset"] = offset,
            ["next_offset"] = offset < ids.Length - rows.Count ? (object)(offset + rows.Count) : null!
        };
    }

    internal static bool Matches(DrawingContext c, Entity e, Window2 w)
    {
        int members = 0;
        // A null result is inconclusive. It must not be reported as either a hit or a miss.
        return Visit(e, Matrix3d.Identity, 0) ?? throw new Fault("UNSUPPORTED_WINDOW_ENTITY",
            "Cannot establish the exact window relation. Restrict types/handles or read the geometry.",
            new Obj { ["handle"] = Hex(e.Handle), ["type"] = Snapshot.Kind(e) });

        bool? Visit(Entity item, Matrix3d toWorld, int depth)
        {
            if (depth > 8 || ++members > 100000)
                throw new Fault("SCAN_LIMIT", "Window test exceeded the block traversal limit.");
            if (item is not BlockReference block)
                return Primitive(item, w, toWorld, depth != 0);
            BlockReader.GuardReference(c, block);
            var def = c.Read<BlockTableRecord>(block.BlockTableRecord);
            if (def.IsLayout || def.IsFromExternalReference || def.IsFromOverlayReference ||
                def.IsUnloaded || def.IsDependent || def.IsAnonymous || def.IsDynamicBlock)
                throw new Fault("PROTECTED_BLOCK", "Select ordinary local static blocks.");

            var child = toWorld * block.BlockTransform;
            bool any = false, uncertain = false;
            bool Decides(Entity part, Matrix3d matrix)
            {
                any = true;
                bool? result = Visit(part, matrix, depth + 1);
                if (!result.HasValue) uncertain = true;
                return result.HasValue && result.Value != w.Within;
            }
            foreach (ObjectId id in def)
            {
                if (id.IsNull || id.IsErased) continue;
                var part = c.Read<Entity>(id);
                if (part is AttributeDefinition attr && (!attr.Constant || attr.Invisible)) continue;
                if (Decides(part, child)) return !w.Within;
            }
            // AttributeReference positions already include the owning insert's transform.
            foreach (ObjectId id in block.AttributeCollection)
            {
                if (id.IsNull || id.IsErased) continue;
                var attribute = c.Read<AttributeReference>(id);
                if (!attribute.Invisible && Decides(attribute, toWorld)) return !w.Within;
            }
            return !any || uncertain ? null : w.Within;
        }
    }

    private static bool? Primitive(Entity e, Window2 w, Matrix3d matrix, bool nested)
    {
        Point3d World(Point3d a) => nested ? a.TransformBy(matrix) : a;
        bool Segment(Point3d a, Point3d b)
        {
            a = World(a);
            b = World(b);
            return w.Line(a.X, a.Y, b.X, b.Y);
        }
        bool? Circular(Point3d center, double radius, double start, double sweep)
        {
            if (!nested) return w.Arc(center.X, center.Y, radius, start, sweep);
            var x = Vector3d.XAxis.TransformBy(matrix);
            var y = Vector3d.YAxis.TransformBy(matrix);
            double scale = x.Length;
            // A tilted, nonuniform or sheared image may project to an ellipse.
            if (scale <= 0 || Math.Abs(x.Z) > scale * 1e-12 || Math.Abs(y.Z) > scale * 1e-12 ||
                Math.Abs(y.Length - scale) > scale * 1e-12 || Math.Abs(x.DotProduct(y)) > scale * scale * 1e-12)
                return null;
            var p = World(center);
            int direction = Math.Sign(x.X * y.Y - x.Y * y.X);
            return w.Arc(p.X, p.Y, scale * radius, Math.Atan2(x.Y, x.X) + direction * start, direction * sweep);
        }
        switch (e)
        {
            case DBPoint p:
                var world = World(p.Position);
                return w.Point(world.X, world.Y);
            case Line line when line.Thickness == 0: return Segment(line.StartPoint, line.EndPoint);
            case Circle disk when disk.Thickness == 0 && disk.Normal.IsEqualTo(Vector3d.ZAxis):
                return Circular(disk.Center, disk.Radius, 0, Math.Tau);
            case Arc arc when arc.Thickness == 0 && arc.Normal.IsEqualTo(Vector3d.ZAxis):
                return Circular(arc.Center, arc.Radius, arc.StartAngle, arc.TotalAngle);
            case Polyline pl when pl.Thickness == 0 && pl.Normal.IsEqualTo(Vector3d.ZAxis):
                int n = pl.NumberOfVertices, count = pl.Closed ? n : n - 1;
                if (n < 2 || n > 100000) return null;
                bool match = w.Within;
                for (int i = 0; i < count; i++)
                {
                    if (pl.GetStartWidthAt(i) != 0 || pl.GetEndWidthAt(i) != 0) return null;
                    if (match != w.Within) continue;
                    var a = pl.GetPoint3dAt(i);
                    double bulge = pl.GetBulgeAt(i);
                    if (bulge == 0)
                        match = Segment(a, pl.GetPoint3dAt((i + 1) % n));
                    else
                    {
                        using var arcSegment = pl.GetArcSegmentAt(i);
                        var center = arcSegment.Center;
                        bool? hit = Circular(center, arcSegment.Radius,
                            Math.Atan2(a.Y - center.Y, a.X - center.X), 4 * Math.Atan(bulge));
                        if (!hit.HasValue) return null;
                        match = hit.Value;
                    }
                }
                return match;
            case DBText or MText or Dimension or Leader or MLeader:
                try
                {
                    var extents = e.GeometricExtents;
                    if (nested) extents.TransformBy(matrix);
                    var min = extents.MinPoint;
                    var max = extents.MaxPoint;
                    return w.Enclosure(min.X, min.Y, max.X, max.Y);
                }
                catch (Gssoft.Gscad.Runtime.Exception) { return null; }
            default: return null;
        }
    }
}

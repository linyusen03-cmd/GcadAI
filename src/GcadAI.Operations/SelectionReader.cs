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
        var ids = result.Status == PromptStatus.OK ? result.Value.GetObjectIds() : [];
        if (ids.Length > 250000) throw new Fault("SELECTION_LIMIT", "Maximum selection is 250000 entities.");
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

    internal static bool Matches(Entity e, Window2 w)
    {
        bool Segment(Point3d a, Point3d b) => w.Line(a.X, a.Y, b.X, b.Y);
        Fault Unsupported() => new("UNSUPPORTED_WINDOW_ENTITY",
            "Restrict types or handles. Exact window tests require points, lines or zero-width WCS +Z circular/polyline curves.",
            new Obj { ["handle"] = Hex(e.Handle), ["type"] = Snapshot.Kind(e) });
        switch (e)
        {
            case DBPoint p: return w.Point(p.Position.X, p.Position.Y);
            case Line line when line.Thickness == 0: return Segment(line.StartPoint, line.EndPoint);
            case Circle disk when disk.Thickness == 0 && disk.Normal.IsEqualTo(Vector3d.ZAxis):
                return w.Arc(disk.Center.X, disk.Center.Y, disk.Radius, 0, Math.Tau);
            case Arc arc when arc.Thickness == 0 && arc.Normal.IsEqualTo(Vector3d.ZAxis):
                return w.Arc(arc.Center.X, arc.Center.Y, arc.Radius, arc.StartAngle, arc.TotalAngle);
            case Polyline pl when pl.Thickness == 0 && pl.Normal.IsEqualTo(Vector3d.ZAxis):
                int n = pl.NumberOfVertices, count = pl.Closed ? n : n - 1;
                if (n < 2 || n > 100000) throw Unsupported();
                bool match = w.Within;
                for (int i = 0; i < count; i++)
                {
                    if (pl.GetStartWidthAt(i) != 0 || pl.GetEndWidthAt(i) != 0) throw Unsupported();
                    if (match != w.Within) continue;
                    var a = pl.GetPoint3dAt(i);
                    double bulge = pl.GetBulgeAt(i);
                    if (bulge == 0)
                        match = Segment(a, pl.GetPoint3dAt((i + 1) % n));
                    else
                    {
                        using var arcSegment = pl.GetArcSegmentAt(i);
                        var center = arcSegment.Center;
                        match = w.Arc(center.X, center.Y, arcSegment.Radius,
                            Math.Atan2(a.Y - center.Y, a.X - center.X), 4 * Math.Atan(bulge));
                    }
                }
                return match;
            default: throw Unsupported();
        }
    }
}

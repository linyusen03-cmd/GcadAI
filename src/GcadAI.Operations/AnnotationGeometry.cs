using Gssoft.Gscad.DatabaseServices;
using Gssoft.Gscad.Geometry;
using static GcadAI.Operations.Coordinates;

namespace GcadAI.Operations;

internal static class AnnotationGeometry
{
    internal static Obj[] ReadBranches(MLeader ml)
    {
        var branches = new List<Obj>();
        int total = 0;
        foreach (int leader in ml.GetLeaderIndexes())
        foreach (int index in ml.GetLeaderLineIndexes(leader))
        {
            int count = ml.VerticesCount(index);
            if (count < 0 || count > 50000 - total || branches.Count >= 4096)
                throw new Fault("OBJECT_TOO_LARGE", "Multileader exceeds the vertex limit.");
            total += count;
            branches.Add(new Obj
            {
                ["leader_index"] = leader, ["line_index"] = index,
                ["vertices"] = Enumerable.Range(0, count).Select(i => XYZ(ml.GetVertex(index, i))).ToArray()
            });
        }
        if (branches.Count != ml.LeaderLineCount || branches.Select(b => b["line_index"]).Distinct().Count() != branches.Count)
            throw new Fault("INVALID_GEOMETRY", "Cannot identify every leader line uniquely.");
        return branches.OrderBy(b => (int)b["line_index"]).ToArray();
    }
}

internal static partial class Writer
{
    private static Point3d[][] ParseBranches(Obj s)
    {
        if (s.Has("branches") == s.Has("vertices"))
            throw Fault.Invalid("Specify either vertices or branches.");
        List<object> raw = s.Has("branches") ? s.List("branches", 2, 16) : [s.List("vertices", 2, 64)];
        var result = new List<Point3d[]>();
        foreach (object item in raw)
        {
            if (item is not List<object> points || points.Count is < 2 or > 64)
                throw Fault.Invalid("Each leader line requires 2..64 points.");
            var line = points.Select(x => Point(x, "vertices")).ToArray();
            for (int i = 1; i < line.Length; i++)
            {
                RequireDistinct(line[i - 1], line[i], "Leader segment");
                if (Math.Abs(line[i].Z - line[0].Z) > 1e-8) throw Fault.Invalid("Leader must be in XY.");
            }
            if (result.Any(v => v[0].DistanceTo(line[0]) <= 1e-6 || v[^1].DistanceTo(line[^1]) > 1e-8))
                throw Fault.Invalid("Specify distinct arrow points and one common text location.");
            result.Add(line);
        }
        return result.ToArray();
    }

    private static void EditBranch(Mutation op, MLeader previous, Obj change)
    {
        if (previous.ContentType != ContentType.MTextContent || previous.LeaderLineCount is < 2 or > 16)
            throw Fault.Invalid("Expected a text multileader with 2..16 branches.");
        change.Only("line_index", "before", "after");
        int index = change.Int("line_index", 0, int.MaxValue);
        var before = Pt(change, "before");
        var after = Pt(change, "after");
        var lines = AnnotationGeometry.ReadBranches(previous);
        var line = lines.SingleOrDefault(b => (int)b["line_index"] == index);
        if (line == null || ((double[][])line["vertices"]).Length < 2 ||
            before.DistanceTo(previous.GetFirstVertex(index)) > 1e-8)
            throw new Fault("STALE_BRANCH", "Leader line index or arrow endpoint changed.");
        RequireDistinct(after, before, "Arrow movement");
        RequireDistinct(after, previous.GetVertex(index, 1), "First segment");
        if (Math.Abs(after.Z - before.Z) > 1e-8 ||
            lines.Any(b => (int)b["line_index"] != index && previous.GetFirstVertex((int)b["line_index"]).DistanceTo(after) < 1e-6))
            throw Fault.Invalid("Arrow must remain in its plane and distinct from other arrows.");
        ((double[][])line["vertices"])[0] = XYZ(after);
        op.VertexCount = lines.Sum(b => ((double[][])b["vertices"]).Length);
        op.Expected["branches"] = lines;
        op.Expected["leader_lines"] = previous.LeaderLineCount;
        op.Expected["text_position"] = XYZ(previous.TextLocation);
        op.Expected["height"] = previous.TextHeight;
        using (var text = previous.MText) op.Expected["text"] = text.Contents;
        op.Configure = (_, entity) => ((MLeader)entity).SetFirstVertex(index, after);
    }

    private static void CreatePlanarShape(Mutation op, Obj s)
    {
        if (op.Kind == "Ellipse")
        {
            var center = Pt(s, "center");
            var axis = Pt(s, "major_axis") - Point3d.Origin;
            double ratio = s.Num("ratio", null, 1e-6, 1);
            if (axis.Z != 0 || axis.Length * ratio < MinLength || ratio >= 1)
                throw Fault.Invalid("Expected a nonzero XY major axis and a minor/major ratio below one.");
            op.Factory = _ => new Ellipse(center, Vector3d.ZAxis, axis, ratio, 0, 2 * Math.PI);
            op.Expected["center"] = XYZ(center);
            op.Expected["major_axis"] = XYZ(axis);
            op.Expected["minor_axis"] = XYZ(Vector3d.ZAxis.CrossProduct(axis) * ratio);
            op.Expected["closed"] = true;
            return;
        }
        var pts = s.List("vertices", 3, 4).Select(x => Point(x, "vertices")).ToArray();
        int n = pts.Length;
        double sign = 0;
        for (int i = 0; i < n; i++)
        {
            var a = pts[i];
            var b = pts[(i + 1) % n];
            var c = pts[(i + 2) % n];
            double turn = (b - a).CrossProduct(c - b).Z;
            if (a.Z != pts[0].Z || Math.Abs(turn) < 1e-8 || sign * turn < 0)
                throw Fault.Invalid("Specify a convex triangular or quadrilateral XY outline in perimeter order.");
            sign = Math.Sign(turn);
        }
        op.VertexCount = n;
        op.Factory = _ => n == 3 ? new Solid(pts[0], pts[1], pts[2]) : new Solid(pts[0], pts[1], pts[3], pts[2]);
        op.Expected["vertices"] = pts.Select(XYZ).ToArray();
        op.Expected["normal"] = XYZ(Vector3d.ZAxis);
        op.Expected["thickness"] = 0d;
    }
}

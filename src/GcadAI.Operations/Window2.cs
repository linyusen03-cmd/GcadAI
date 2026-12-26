namespace GcadAI.Operations;

// Inclusive rectangle in WCS XY. Tests centerline geometry, not pixels or a filled disk.
internal sealed class Window2
{
    internal bool Within { get; }
    private readonly double left, bottom, right, top;

    internal Window2(Obj p)
    {
        if (p.Has("bbox")) throw Fault.Invalid("Choose window or bbox.");
        Within = p.Str("window_mode") switch
        {
            "within" => true,
            "crossing" => false,
            _ => throw Fault.Invalid("window_mode must be within or crossing.")
        };
        var values = p.List("window", 4, 4);
        left = Obj.Number(values[0], "minX");
        bottom = Obj.Number(values[1], "minY");
        right = Obj.Number(values[2], "maxX");
        top = Obj.Number(values[3], "maxY");
        if (left >= right || bottom >= top) throw Fault.Invalid("Expected nonempty [minX,minY,maxX,maxY].");
    }

    internal bool Point(double x, double y) => x >= left && x <= right && y >= bottom && y <= top;

    // Bounds can prove a nonempty annotation lies wholly in or wholly out. A partial
    // overlap cannot establish a hit, in particular across whitespace between glyphs.
    internal bool? Enclosure(double x, double y, double x2, double y2)
    {
        if (!double.IsFinite(x) || !double.IsFinite(y) || !double.IsFinite(x2) || !double.IsFinite(y2) ||
            x > x2 || y > y2) return null;
        if (x2 < left || x > right || y2 < bottom || y > top) return false;
        return Point(x, y) && Point(x2, y2) ? true : null;
    }

    internal bool Line(double x, double y, double x2, double y2)
    {
        if (Within) return Point(x, y) && Point(x2, y2);
        double enter = 0, exit = 1;
        bool Clip(double p, double d, double min, double max)
        {
            if (d == 0) return p >= min && p <= max;
            double t1 = (min - p) / d, t2 = (max - p) / d;
            enter = Math.Max(enter, Math.Min(t1, t2));
            exit = Math.Min(exit, Math.Max(t1, t2));
            return enter <= exit;
        }
        return Clip(x, x2 - x, left, right) && Clip(y, y2 - y, bottom, top);
    }

    internal bool Arc(double x, double y, double r, double start, double sweep)
    {
        if (!double.IsFinite(r) || r <= 0 || !double.IsFinite(start) || !double.IsFinite(sweep) ||
            sweep == 0 || Math.Abs(sweep) > Math.Tau + 1e-12)
            throw Fault.Invalid("Invalid circular segment.");
        if (sweep < 0) { start += sweep; sweep = -sweep; }
        // Compare in center-relative coordinates to avoid large-coordinate cancellation.
        double l = left - x, h = right - x, b = bottom - y, t = top - y;
        double eps = r * 8e-15;
        bool OnSweep(double a)
        {
            double delta = (a - start) % Math.Tau;
            if (delta < 0) delta += Math.Tau;
            return delta <= sweep + 1e-14 || delta >= Math.Tau - 1e-14;
        }
        bool Inside(double a)
        {
            double px = r * Math.Cos(a), py = r * Math.Sin(a);
            return px >= l - eps && px <= h + eps && py >= b - eps && py <= t + eps;
        }
        if (Within)
        {
            if (!Inside(start) || !Inside(start + sweep)) return false;
            for (int i = 0; i < 4; i++)
            {
                double a = i * Math.PI / 2;
                if (OnSweep(a) && !Inside(a)) return false;
            }
            return true;
        }
        if (Inside(start) || Inside(start + sweep)) return true;
        bool Edge(double fixedAxis, double min, double max, bool vertical)
        {
            if (Math.Abs(fixedAxis) > r + eps) return false;
            double rem = Math.Sqrt(Math.Max(0, (r - Math.Abs(fixedAxis)) * (r + Math.Abs(fixedAxis))));
            bool Hit(double free) => free >= min - eps && free <= max + eps &&
                OnSweep(vertical ? Math.Atan2(free, fixedAxis) : Math.Atan2(fixedAxis, free));
            return Hit(rem) || Hit(-rem);
        }
        return Edge(l, b, t, true) || Edge(h, b, t, true) || Edge(b, l, h, false) || Edge(t, l, h, false);
    }
}

// Adapted from AI-GCAD Bridge 0.8.0 for GcadAI 2026.
#nullable disable
using System;
using System.Collections;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using Gssoft.Gscad.DatabaseServices;
using static GcadAI.Operations.DrawingContext;

namespace GcadAI.Operations
{
    internal static class Verification
    {
        private static readonly HashSet<string> exact = new HashSet<string> { "row", "column", "rows", "columns", "color_index", "lineweight", "loops", "rgb", "labels_ignored", "points" };
        private static bool Numeric(object n) => n is double || n is int || n is long || n is byte || n is short;
        // An object is a subset assertion; ordered arrays must have identical lengths.
        public static string Difference(object expected, object actual, double tolerance, string path = "")
        {
            if (expected is Obj map)
            {
                if (!(actual is Obj a))
                    return path;
                foreach (var kv in map)
                {
                    string field = string.IsNullOrEmpty(path) ? kv.Key : path + "." + kv.Key;
                    if (!a.TryGetValue(kv.Key, out object other))
                        return field;
                    string d = Difference(kv.Value, other, exact.Contains(kv.Key) ? 0 : tolerance, field);
                    if (d != null)
                        return d;
                }
                return null;
            }
            if (expected is IList seq)
            {
                if (!(actual is IList other) || seq.Count != other.Count)
                    return path + ".length";
                for (int i = 0; i < seq.Count; i++)
                {
                    string d = Difference(seq[i], other[i], tolerance, path + "[" + i + "]");
                    if (d != null)
                        return d;
                }
                return null;
            }
            if (Numeric(expected) && Numeric(actual))
                return Math.Abs(Convert.ToDouble(expected) - Convert.ToDouble(actual)) <= tolerance ? null : path;
            return Equals(expected, actual) ? null : path;
        }
        public static Obj Verify(DrawingContext c, Obj p)
        {
            p.Only("document_id", "space", "checks", "tolerance", "failures_only");
            double tol = p.Num("tolerance", 1e-7, 0, 1e6);
            bool failuresOnly = p.Bool("failures_only");
            Obj[] checks = p.Objects("checks", 1, 10000);
            var rows = new List<Obj>();
            var watch = Stopwatch.StartNew();
            var seen = new HashSet<long>();
            int valid = 0;
            foreach (var item in checks)
            {
                if (watch.ElapsedMilliseconds > 20000)
                    throw new Fault("SCAN_LIMIT", "Verification took over 20 seconds. Use smaller groups.");
                item.Only("handle", "expect", "exists", "table_range", "chord_tolerance");
                long h = HandleValue(item.Str("handle"));
                if (!seen.Add(h))
                    throw Fault.Invalid("Duplicate verification handle. Combine expectations for one entity.");
                bool required = item.Bool("exists", true);
                if (!required && (item.Has("expect") || item.Has("table_range")))
                    throw Fault.Invalid("Absent checks have no expected fields.");
                var expected = item.Has("expect") ? item.Map("expect") : new Obj();
                Projection.Check(expected.Keys);
                if (item.Has("chord_tolerance") && !expected.Has("geometry"))
                    throw Fault.Invalid("Use chord_tolerance with expect.geometry.");
                if (item.Has("table_range") && !expected.Has("cells") && !expected.Has("cell_formats"))
                    throw Fault.Invalid("Use table_range with expect.cells or expect.cell_formats.");
                var e = c.Find(h);
                bool found = e != null;
                string diff = found == required ? null : "exists";
                if (found && required && expected.Count > 0)
                {
                    var args = new Obj { ["fields"] = expected.Keys.Cast<object>().ToList() };
                    if (item.Has("table_range"))
                        args["table_range"] = item.Map("table_range");
                    if (item.Has("chord_tolerance"))
                        args["chord_tolerance"] = item["chord_tolerance"];
                    var actual = new Projection(args).Read(c, e);
                    diff = Difference(expected, actual, tol);
                }
                if (diff == null)
                    valid++;
                if (!failuresOnly || diff != null)
                    rows.Add(new Obj { ["handle"] = h.ToString("X"), ["exists"] = found, ["ok"] = diff == null, ["first_difference"] = diff });
            }
            var r = c.Envelope();
            r["ok"] = checks.Length == valid;
            r["checked"] = checks.Length;
            r["passed"] = valid;
            r["failed"] = checks.Length - valid;
            r["results"] = rows;
            r["tolerance"] = tol;
            return r;
        }
    }
}

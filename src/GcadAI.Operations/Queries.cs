// Adapted from AI-GCAD Bridge 0.8.0 for GcadAI 2026.
#nullable disable
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using Gssoft.Gscad.DatabaseServices;
using static GcadAI.Operations.DrawingContext;

namespace GcadAI.Operations
{
    internal sealed class Projection
    {
        static readonly HashSet<string> basic = new HashSet<string> { "handle", "type", "class", "dxf", "layer", "color_index", "bounds" };
        static readonly HashSet<string> known = new HashSet<string>(
            ("handle type class dxf layer color_index rgb linetype lineweight visible etag bounds " +
            "start end center radius position normal thickness length area start_angle end_angle " +
            "vertices bulges widths elevation closed text contents height width rotation text_style width_factor alignment alignment_point tag constant invisible prompt " +
            "name definition dynamic transform scale attributes rows columns table_style table_digest format_digest cells cell_formats major_axis minor_axis " +
            "arrow leader_lines branches dim_style dim_scale dim_lfac chord far_chord leader_end axis origin arc_point second_start second_end text_position measurement dim_line_point pattern loops pattern_scale pattern_angle associative linetype_scale geometry").Split(' '));
        readonly HashSet<string> fields;
        readonly bool light;
        readonly Obj range;
        readonly double chordTolerance;
        int remaining = 10 * 1024 * 1024;
        public Projection(Obj p)
        {
            if (p.Has("fields"))
            {
                fields = new HashSet<string>(p.Words("fields", 80));
                Check(fields);
                light = fields.All(k => basic.Contains(k));
            }
            if (p.Has("table_range"))
            {
                if (fields != null && !fields.Contains("cells") && !fields.Contains("cell_formats"))
                    throw Fault.Invalid("Include cells or cell_formats in fields when using table_range.");
                range = p.Map("table_range");
            }
            if (p.Has("chord_tolerance"))
            {
                if (fields == null || !fields.Contains("geometry"))
                    throw Fault.Invalid("chord_tolerance requires geometry in fields.");
                chordTolerance = p.Num("chord_tolerance", null, 1e-10, 1e6);
            }
        }
        public static void Check(IEnumerable<string> keys)
        {
            foreach (string k in keys)
                if (!known.Contains(k))
                    throw Fault.Invalid("Unknown entity field: " + k);
        }
        public Obj Read(DrawingContext c, Entity e)
        {
            Obj data;
            if (light)
            {
                var cls = e.GetRXClass();
                data = new Obj
                {
                    ["type"] = Snapshot.Kind(e),
                    ["handle"] = Hex(e.Handle),
                    ["layer"] = e.Layer,
                    ["color_index"] = e.ColorIndex,
                    ["class"] = cls.Name,
                    ["dxf"] = cls.DxfName
                };
            }
            else
                data = Snapshot.EntityData(c, e, fields == null || fields.Contains("etag") || fields.Contains("table_digest") || fields.Contains("format_digest"));
            if (fields != null)
                foreach (var k in data.Keys.ToArray())
                    if (k != "handle" && k != "type" && !fields.Contains(k))
                        data.Remove(k);
            if (fields?.Contains("bounds") == true)
                data["bounds"] = Snapshot.Bounds(e);
            if (fields?.Contains("geometry") == true)
                data["geometry"] = CurveTrace.Read(c, e, chordTolerance);
            if (e is Table table && (fields?.Contains("cells") == true || (range != null && fields == null)))
                data["cells"] = Snapshot.TableGrid(table, range ?? new Obj());
            if (e is Table native && fields?.Contains("cell_formats") == true)
                data["cell_formats"] = Snapshot.TableFormats(native, range ?? new Obj(), true);
            Angles.Export(data);
            remaining -= Json.Bytes(data).Length + 1;
            if (remaining < 0)
                throw new Fault("RESPONSE_TOO_LARGE", "Request fewer entities, cells or fields.");
            return data;
        }
    }

    internal static class Queries
    {
        private static HashSet<string> Filter(Obj p, string key) =>
            p.Has(key) ? new HashSet<string>(p.Words(key, 2048), StringComparer.OrdinalIgnoreCase) : null;

        private static readonly HashSet<string> DimensionTypes = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            nameof(AlignedDimension), nameof(RotatedDimension), nameof(RadialDimension), nameof(DiametricDimension),
            nameof(OrdinateDimension), nameof(ArcDimension), nameof(Point3AngularDimension), nameof(LineAngularDimension2)
        };
        private static double? Measure(Entity e, string field)
        {
            try
            {
                switch (field)
                {
                    case "radius":
                        if (e is Circle round) return round.Radius;
                        if (e is Arc arc) return arc.Radius;
                        break;
                    case "length":
                        if (e is Line segment) return segment.Length;
                        if (e is Arc part) return part.Length;
                        if (e is Circle disk) return 2 * Math.PI * disk.Radius;
                        if (e is Polyline path && path.NumberOfVertices >= 2) return path.Length;
                        break;
                    case "area":
                        if (e is Circle circle) return Math.PI * circle.Radius * circle.Radius;
                        if (e is Polyline loop && loop.Closed && loop.NumberOfVertices >= 2) return loop.Area;
                        if (e is Hatch hatch) return hatch.Area;
                        break;
                    case "measurement":
                        if (e is Dimension dim) return dim.Measurement;
                        break;
                }
            }
            catch (Gssoft.Gscad.Runtime.Exception) { return null; }
            return null;
        }
        public static Obj Query(DrawingContext c, Obj p)
        {
            p.Only("document_id", "space", "fields", "table_range", "types", "layers", "block_names", "handles", "closed",
                "text_contains", "color_index", "bbox", "bbox_mode", "offset", "limit", "count_only", "summary", "chord_tolerance",
                "length_range", "area_range", "linetypes", "attribute_equals", "include_extents", "stats", "window", "window_mode");
            int offset = p.Int("offset", 0, int.MaxValue, 0), limit = p.Int("limit", 1, 5000, 200);
            bool countOnly = p.Bool("count_only"), summary = p.Bool("summary");
            Measurements stats = null;
            string metricUnit = "drawing_units";
            if (p.Has("stats"))
            {
                stats = new Measurements(p.Map("stats"));
                if (p.Has("limit") || p.Has("offset") || p.Has("fields") || p.Has("table_range") ||
                    p.Has("chord_tolerance") || (p.Has("count_only") && !countOnly))
                    throw Fault.Invalid("stats covers the entire filter. Omit pagination, projections and count_only=false.");
                if (stats.Field == "area")
                    metricUnit = "drawing_units_squared";
                if (stats.Field == "measurement")
                {
                    var kinds = p.Has("types") ? p.Words("types", 2048) : Array.Empty<string>();
                    if (kinds.Length != 1 || !DimensionTypes.Contains(kinds[0]))
                        throw Fault.Invalid("Specify one concrete dimension class, not the mixed DXF DIMENSION alias.");
                    if (kinds[0].Equals(nameof(Point3AngularDimension), StringComparison.OrdinalIgnoreCase)
                        || kinds[0].Equals(nameof(LineAngularDimension2), StringComparison.OrdinalIgnoreCase))
                        metricUnit = "degrees";
                }
                countOnly = true;
            }
            bool extents = p.Bool("include_extents");
            double[][] combined = null;
            var advanced = new QueryFilters(p);
            var proj = new Projection(p);
            var types = Filter(p, "types");
            var layers = Filter(p, "layers");
            var names = Filter(p, "block_names");
            string text = p.Has("text_contains") ? p.Str("text_contains", null, 1024) : null;
            int color = p.Int("color_index", 0, 256, -1);
            bool? closed = p.Has("closed") ? p.Bool("closed") : (bool?)null;
            var window = p.Has("window") || p.Has("window_mode") ? new Window2(p) : null;
            var bbox = p.Has("bbox") ? Coordinates.Box(p, "bbox") : null;
            string mode = p.Str("bbox_mode", "intersects");
            if ((mode != "intersects" && mode != "within") || (p.Has("bbox_mode") && bbox == null))
                throw Fault.Invalid("bbox_mode requires bbox and must be intersects or within.");
            int scanned = 0, matched = 0, noBounds = 0;
            var rows = new List<Obj>();
            var byType = new Obj();
            var byLayer = new Obj();
            var missing = new List<string>();
            var sw = Stopwatch.StartNew();

            void Consider(Entity e)
            {
                scanned++;
                if ((scanned & 63) == 0 && sw.ElapsedMilliseconds > 20000)
                    throw new Fault("SCAN_LIMIT", "Scan exceeded 20 seconds. Query specific handles.");
                if (!Snapshot.IsType(e, types) || (layers != null && !layers.Contains(e.Layer)))
                    return;
                if (color != -1 && e.ColorIndex != color)
                    return;
                if (closed.HasValue && (!(e is Curve curve) || curve.Closed != closed.Value))
                    return;
                if (names != null && (!(e is BlockReference block) || e is Table || !names.Contains(Snapshot.EffectiveName(c, block))))
                    return;
                if (text != null && (Snapshot.Text(e)?.IndexOf(text, StringComparison.OrdinalIgnoreCase) ?? -1) < 0)
                    return;
                if (!advanced.Match(c, e) || (window != null && !SelectionReader.Matches(c, e, window)))
                    return;
                if (bbox != null || extents)
                {
                    double[][] b = Snapshot.Bounds(e);
                    if (b == null)
                    {
                        noBounds++;
                        if (bbox != null)
                            return;
                    }
                    else if (bbox != null && mode == "within")
                    {
                        if (b[0][0] < bbox[0] || b[0][1] < bbox[1] || b[1][0] > bbox[2] || b[1][1] > bbox[3])
                            return;
                    }
                    else if (bbox != null && (b[1][0] < bbox[0] || b[1][1] < bbox[1] || b[0][0] > bbox[2] || b[0][1] > bbox[3]))
                        return;
                    if (extents && b != null)
                    {
                        if (combined == null)
                            combined = b;
                        else
                            for (int i = 0; i < 3; i++)
                            {
                                combined[0][i] = Math.Min(combined[0][i], b[0][i]);
                                combined[1][i] = Math.Max(combined[1][i], b[1][i]);
                            }
                    }
                }
                if (summary)
                {
                    string k = Snapshot.Kind(e), l = e.Layer;
                    byType[k] = ((int?)byType.Get(k) ?? 0) + 1;
                    byLayer[l] = ((int?)byLayer.Get(l) ?? 0) + 1;
                }
                if (stats != null)
                {
                    double? value = Measure(e, stats.Field);
                    stats.Add(e.Handle.Value, metricUnit == "degrees" ? value * Angles.Degrees : value);
                }
                if (matched++ < offset || rows.Count >= limit || countOnly)
                    return;
                rows.Add(proj.Read(c, e));
            }
            if (p.Has("handles"))
            {
                foreach (long h in p.Words("handles", 5000).Select(HandleValue).Distinct())
                {
                    var e = c.Find(h);
                    if (e == null)
                        missing.Add(h.ToString("X"));
                    else
                        Consider(e);
                }
            }
            else
            {
                foreach (ObjectId id in c.Owner)
                    if (!id.IsNull && !id.IsErased)
                        Consider(c.Read<Entity>(id));
            }
            var r = c.Envelope();
            if (stats != null)
            {
                var values = stats.Finish();
                values["unit"] = metricUnit;
                r["stats"] = values;
                r["insunits"] = (int)c.Db.Insunits;
            }
            r["scanned"] = scanned;
            r["count"] = matched;
            r["entities"] = rows;
            r["offset"] = offset;
            r["next_offset"] = !countOnly && matched > offset + rows.Count ? (object)(offset + rows.Count) : null;
            if (p.Has("handles"))
                r["missing_in_space"] = missing;
            if (extents)
                r["extents"] = combined;
            if (bbox != null)
                r["spatial_test"] = "wcs_xy_extents_" + mode;
            if (window != null) r["spatial_test"] = "wcs_xy_geometry_" + p.Str("window_mode");
            if (extents || bbox != null)
                r["unavailable_bounds"] = noBounds;
            if (summary)
            {
                r["by_type"] = byType;
                r["by_layer"] = byLayer;
            }
            return r;
        }
    }
}

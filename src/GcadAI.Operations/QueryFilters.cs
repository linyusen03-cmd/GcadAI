// Adapted from AI-GCAD Bridge 0.8.0 for GcadAI 2026.
#nullable disable
using System;
using System.Collections.Generic;
using Gssoft.Gscad.DatabaseServices;

namespace GcadAI.Operations
{
    /// <summary>Optional filters that operate on native objects without editing them.</summary>
    internal sealed class QueryFilters
    {
        private readonly double[] lengths;
        private readonly double[] areas;
        private readonly HashSet<string> linetypes;
        private readonly Dictionary<string, string> attributes;

        internal QueryFilters(Obj p)
        {
            lengths = Range(p, "length_range");
            areas = Range(p, "area_range");
            if (p.Has("linetypes"))
                linetypes = new HashSet<string>(p.Words("linetypes", 2048), StringComparer.OrdinalIgnoreCase);
            if (p.Has("attribute_equals"))
            {
                attributes = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                var values = p.Map("attribute_equals");
                if (values.Count < 1 || values.Count > 256)
                    throw Fault.Invalid("Provide 1..256 attributes.");
                foreach (var pair in values)
                {
                    string tag = Obj.StringValue(pair.Key, "attribute tag");
                    if (attributes.ContainsKey(tag))
                        throw Fault.Invalid("Repeated attribute tag.");
                    attributes[tag] = Obj.StringValue(pair.Value, "attribute text", 2048, true);
                }
            }
        }

        private static double[] Range(Obj p, string key)
        {
            if (!p.Has(key))
                return null;
            var a = p.List(key, 2, 2);
            double lo = Obj.Number(a[0], key, 0, 1e26), hi = Obj.Number(a[1], key, 0, 1e26);
            if (lo > hi)
                throw Fault.Invalid(key + " must be [minimum,maximum].");
            return new[] { lo, hi };
        }

        private static bool InRange(double? value, double[] range)
            => range == null || (value.HasValue && value >= range[0] && value <= range[1]);

        public bool Match(DrawingContext c, Entity entity)
        {
            if (linetypes != null && !linetypes.Contains(entity.Linetype))
                return false;
            if (lengths != null || areas != null)
            {
                double? length = null, area = null;
                try
                {
                    switch (entity)
                    {
                        case Line line:
                            length = line.Length;
                            break;
                        case Arc arc:
                            length = arc.Length;
                            break;
                        case Circle circle:
                            length = 2 * Math.PI * circle.Radius;
                            area = Math.PI * circle.Radius * circle.Radius;
                            break;
                        case Polyline pl when pl.NumberOfVertices >= 2:
                            length = pl.Length;
                            if (areas != null && pl.Closed)
                                area = pl.Area;
                            break;
                        case Hatch hatch when areas != null:
                            area = hatch.Area;
                            break;
                    }
                }
                catch (Gssoft.Gscad.Runtime.Exception) { return false; }
                if (!InRange(length, lengths) || !InRange(area, areas))
                    return false;
            }
            if (attributes == null)
                return true;
            if (!(entity is BlockReference block) || entity is Table)
                return false;
            var found = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (ObjectId id in block.AttributeCollection)
            {
                var attribute = c.Read<AttributeReference>(id);
                if (attributes.TryGetValue(attribute.Tag, out var expected) &&
                   (!found.Add(attribute.Tag) || expected != attribute.TextString))
                    return false;
            }
            return found.Count == attributes.Count;
        }
    }
}

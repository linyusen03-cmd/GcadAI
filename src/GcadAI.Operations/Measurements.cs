// Adapted from AI-GCAD Bridge 0.8.0 for GcadAI 2026.
#nullable disable
using System;
using System.Collections.Generic;

namespace GcadAI.Operations
{
    // Shared numeric policy. No access to live native objects is needed to test the boundaries.
    internal static class OffsetLimits
    {
        public static double Radius(double original, double distance)
        {
            double next = original + distance;
            if (!(original > 0 && Math.Abs(distance) > 1e-7 && Math.Abs(distance) <= 1e12 &&
                next >= 1e-8 && next <= 1e10 && next != original))
                throw Fault.Invalid("The resulting radius must be distinct and in [1e-8, 1e10] drawing units.");
            return next;
        }
    }

    /// <summary>One pass over the complete filtered set. Counts are exact even when samples are limited.</summary>
    internal sealed class Measurements
    {
        public readonly string Field;
        private readonly double? lower, upper;
        private readonly int sampleLimit;
        private readonly List<Obj> examples = new List<Obj>();
        private int valid, missing, outside;
        private double minimum, maximum, total, compensation;

        public Measurements(Obj options)
        {
            options.Only("field", "range", "sample_limit");
            Field = options.Str("field");
            if (Field != "radius" && Field != "length" && Field != "area" && Field != "measurement")
                throw Fault.Invalid("stats.field must be radius, length, area or measurement.");
            sampleLimit = options.Int("sample_limit", 0, 64, 8);
            if (options.Has("range"))
            {
                var interval = options.List("range", 2, 2);
                lower = Obj.Number(interval[0], "range[0]", -1e26, 1e26);
                upper = Obj.Number(interval[1], "range[1]", -1e26, 1e26);
                if (lower > upper)
                    throw Fault.Invalid("stats.range requires [minimum,maximum].");
            }
        }

        public void Add(long handle, double? number)
        {
            bool unavailable = !number.HasValue || double.IsNaN(number.Value) || double.IsInfinity(number.Value);
            if (unavailable)
                missing++;
            else
            {
                double value = number.Value;
                if (valid == 0 || value < minimum) minimum = value;
                if (valid == 0 || value > maximum) maximum = value;
                // Neumaier compensated sum. Reject overflow instead of returning a misleading partial total.
                double newTotal = total + value;
                compensation += Math.Abs(total) >= Math.Abs(value) ? (total - newTotal) + value : (value - newTotal) + total;
                total = newTotal;
                valid++;
                if (!lower.HasValue || (value >= lower.Value && value <= upper.Value))
                    return;
                outside++;
            }
            if (examples.Count < sampleLimit)
                examples.Add(new Obj
                {
                    ["handle"] = handle.ToString("X"),
                    ["value"] = unavailable ? null : (object)number.Value
                });
        }

        public Obj Finish()
        {
            double sum = total + compensation;
            if (double.IsNaN(sum) || double.IsInfinity(sum))
                throw new Fault("STATS_OVERFLOW", "Narrow the selection. The sum cannot be represented.");
            var result = new Obj
            {
                ["field"] = Field,
                ["valid"] = valid,
                ["missing"] = missing,
                ["min"] = valid == 0 ? null : (object)minimum,
                ["max"] = valid == 0 ? null : (object)maximum,
                ["sum"] = valid == 0 ? null : (object)sum,
                ["mean"] = valid == 0 ? null : (object)(sum / valid)
            };
            if (lower.HasValue)
            {
                result["range"] = new double[] { lower.Value, upper.Value };
                result["outside"] = outside;
            }
            if (outside + missing > 0)
            {
                result["exceptions"] = examples;
                result["omitted"] = outside + missing - examples.Count;
            }
            return result;
        }
    }
}

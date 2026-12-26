// Adapted from AI-GCAD Bridge 0.8.0 for GcadAI 2026.
#nullable disable
using System;
using System.Collections.Generic;
using System.Linq;
using System.Security.Cryptography;

namespace GcadAI.Operations
{
    internal sealed class Fault : Exception
    {
        public readonly string Kind;
        public readonly int Code;
        public readonly Obj Details;
        public Fault(string kind, string message, Obj details = null, int code = -32000) : base(message)
        {
            Kind = kind;
            Details = details ?? new Obj();
            Code = code;
        }
        public static Fault Invalid(string message) => new Fault("INVALID_PARAMS", message, null, -32602);
        public Obj Error()
        {
            Details["kind"] = Kind;
            return new Obj { ["code"] = Code, ["message"] = Message, ["data"] = Details };
        }
    }

    internal sealed class Obj : Dictionary<string, object>
    {
        public Obj() : base(StringComparer.Ordinal) { }
        public Obj(Obj other) : base(other, StringComparer.Ordinal) { }
        public object Get(string key) => TryGetValue(key, out object x) ? x : null;
        public bool Has(string key) => ContainsKey(key);
        public void Only(params string[] allowed)
        {
            foreach (string key in Keys)
                if (Array.IndexOf(allowed, key) < 0)
                    throw Fault.Invalid("Unknown parameter: " + key);
        }
        public string Str(string key, string fallback = null, int max = 256, bool allowEmpty = false)
        {
            if (!Has(key) && fallback != null)
                return fallback;
            return StringValue(Get(key), key, max, allowEmpty);
        }
        public static string StringValue(object value, string name, int max = 256, bool allowEmpty = false)
        {
            if (!(value is string s) || (!allowEmpty && string.IsNullOrWhiteSpace(s)) || s.Length > max || s.Contains("\0"))
                throw Fault.Invalid(name + " must be " + (allowEmpty ? "a" : "a nonempty") + " string of at most " + max + " characters.");
            return s;
        }
        public bool Bool(string key, bool fallback = false)
        {
            if (!Has(key))
                return fallback;
            if (this[key] is bool b)
                return b;
            throw Fault.Invalid(key + " must be boolean.");
        }
        public int Int(string key, int min, int max, int? fallback = null)
        {
            if (!Has(key) && fallback.HasValue)
                return fallback.Value;
            object x = Get(key);
            if (x is long n && n >= min && n <= max)
                return (int)n;
            if (x is int i && i >= min && i <= max)
                return i;
            throw Fault.Invalid(key + " must be an integer in [" + min + ", " + max + "].");
        }
        public double Num(string key, double? fallback = null, double min = -1e12, double max = 1e12)
        {
            if (!Has(key) && fallback.HasValue)
                return fallback.Value;
            return Number(Get(key), key, min, max);
        }
        public static double Number(object obj, string name, double min = -1e12, double max = 1e12)
        {
            if (obj is double || obj is long || obj is int)
            {
                double d = Convert.ToDouble(obj);
                if (d >= min && d <= max)
                    return d;
            }
            throw Fault.Invalid(name + " must be a finite number in [" + min + ", " + max + "].");
        }
        public Obj Map(string key) => Get(key) as Obj ?? throw Fault.Invalid(key + " must be an object.");
        public List<object> List(string key, int min = 1, int max = 50000)
        {
            if (Get(key) is List<object> a && a.Count >= min && a.Count <= max)
                return a;
            throw Fault.Invalid(key + " must be an array of " + min + ".." + max + " elements.");
        }
        public Obj[] Objects(string key, int min = 1, int max = 50000) =>
            List(key, min, max).Select(v => v as Obj ?? throw Fault.Invalid(key + " entries must be objects.")).ToArray();
        public string[] Words(string key, int max = 256) => List(key, 1, max).Select(v => StringValue(v, key)).ToArray();
        public string Digest()
        {
            return Convert.ToHexString(SHA256.HashData(Json.Canonical(this))).ToLowerInvariant();
        }
    }
}

using System.Buffers;
using System.Text.Json;

namespace GcadAI.Operations;

internal static class Json
{
    private const int MaxBytes = 16 * 1024 * 1024;
    private static readonly JsonSerializerOptions Options = new() { MaxDepth = 32 };

    public static Obj Import(JsonElement args)
    {
        object Read(JsonElement item, int depth)
        {
            if (depth > 32) throw Fault.Invalid("Nesting exceeds 32 levels.");
            switch (item.ValueKind)
            {
                case JsonValueKind.Object:
                    var result = new Obj();
                    foreach (var entry in item.EnumerateObject())
                        if (!result.TryAdd(entry.Name, Read(entry.Value, depth + 1)))
                            throw Fault.Invalid("Duplicate field: " + entry.Name);
                    return result;
                case JsonValueKind.Array:
                    return item.EnumerateArray().Select(x => Read(x, depth + 1)).ToList();
                case JsonValueKind.Number:
                    if (item.TryGetInt64(out var integer)) return integer;
                    if (item.TryGetDouble(out var number) && double.IsFinite(number)) return number;
                    throw Fault.Invalid("Non-finite number.");
                case JsonValueKind.String: return item.GetString()!;
                case JsonValueKind.True: case JsonValueKind.False: return item.GetBoolean();
                default: throw Fault.Invalid("Supply explicit values or omit optional fields.");
            }
        }
        return Read(args, 0) as Obj ?? throw Fault.Invalid("Expected an argument object.");
    }

    public static byte[] Bytes(Obj obj)
    {
        byte[] bytes;
        try { bytes = JsonSerializer.SerializeToUtf8Bytes(obj, Options); }
        catch (ArgumentException) { throw new Fault("INVALID_NUMBER", "Unrepresentable CAD data."); }
        if (bytes.Length > MaxBytes) throw new Fault("RESPONSE_TOO_LARGE", "Reduce page size or request fewer fields.");
        return bytes;
    }

    public static JsonElement Export(Obj obj) => JsonSerializer.Deserialize<JsonElement>(Bytes(obj), Options);

    public static ReadOnlySpan<byte> Canonical(Obj obj)
    {
        var buffer = new ArrayBufferWriter<byte>();
        using var writer = new Utf8JsonWriter(buffer);
        void Write(JsonElement value)
        {
            switch (value.ValueKind)
            {
                case JsonValueKind.Object:
                    writer.WriteStartObject();
                    foreach (var p in value.EnumerateObject().OrderBy(p => p.Name, StringComparer.Ordinal))
                    {
                        writer.WritePropertyName(p.Name);
                        Write(p.Value);
                    }
                    writer.WriteEndObject();
                    break;
                case JsonValueKind.Array:
                    writer.WriteStartArray();
                    foreach (var item in value.EnumerateArray()) Write(item);
                    writer.WriteEndArray();
                    break;
                default: value.WriteTo(writer); break;
            }
        }
        Write(Export(obj));
        writer.Flush();
        return buffer.WrittenSpan;
    }
}

internal static class Angles
{
    internal const double Degrees = 180 / Math.PI;
    private static readonly string[] Keys = ["rotation", "start_angle", "end_angle", "pattern_angle", "angle"];
    public static bool IsAngle(string key) => Keys.Contains(key, StringComparer.Ordinal);
    public static void Import(Obj row)
    {
        foreach (var key in Keys)
            if (row.Has(key)) row[key] = row.Num(key, null, -360, 360) / Degrees;
    }
    public static void Export(Obj row)
    {
        foreach (var key in Keys)
            if (row.Get(key) is double angle) row[key] = angle * Degrees;
        if (row.Get("type") is "Point3AngularDimension" or "LineAngularDimension2" && row.Get("measurement") is double measurement)
            row["measurement"] = measurement * Degrees;
    }
}

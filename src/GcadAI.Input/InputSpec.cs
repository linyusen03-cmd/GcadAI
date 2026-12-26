using System.Globalization;
using System.Text.Json;

namespace GcadAI.Input;

internal sealed class InputFault(string code, string message) : Exception(message)
{
    public string Code { get; } = code;
    internal static InputFault Invalid(string message) => new("INVALID_PARAMS", message);
}

internal sealed class InputSpec
{
    public string Kind { get; }
    public int? TimeoutMs { get; }
    public bool Spaces { get; } = true;
    public string[] Keywords { get; } = [];
    public double Min { get; }
    public double Max { get; }
    public int MaxLength { get; } = 1024;
    private readonly string[] messages;
    private readonly object?[] defaults = new object?[2];

    public InputSpec(string kind, JsonElement? options)
    {
        Kind = kind;
        var args = new Dictionary<string, JsonElement>(StringComparer.Ordinal);
        if (options.HasValue)
        {
            if (options.Value.ValueKind != JsonValueKind.Object) throw InputFault.Invalid("options 必须是对象。");
            foreach (var entry in options.Value.EnumerateObject())
                if (!args.TryAdd(entry.Name, entry.Value)) throw InputFault.Invalid("输入选项重复。");
        }
        string Text(string name, string fallback) =>
            args.Remove(name, out var item) ? StringValue(item, 160, true) : fallback;
        int Integer(string name, int fallback, int lo, int hi)
        {
            if (!args.Remove(name, out var item)) return fallback;
            if (item.ValueKind == JsonValueKind.Number && item.TryGetInt32(out int n) && n >= lo && n <= hi) return n;
            throw InputFault.Invalid(name + " 超出整数范围。");
        }
        double Number(string name, double fallback) => args.Remove(name, out var item) ? Finite(item) : fallback;
        if (args.ContainsKey("timeout_ms")) TimeoutMs = Integer("timeout_ms", 0, 1, 3600000);
        string prompt = kind switch
        {
            "point" => "指定点",
            "two_points" => "指定第一点",
            "angle" => "指定角度（度）",
            "distance" => "指定距离（图纸单位）",
            "integer" => "输入整数",
            "real" => "输入实数",
            "string" => "输入文字",
            "keyword" => "选择关键字",
            "entity" => "选择一个图元",
            "selection" => "选择图元，回车确认",
            _ => throw InputFault.Invalid("未知输入类型。")
        };
        messages = [Text("message", prompt), kind == "two_points" ? Text("second_message", "指定第二点") : ""];
        switch (kind)
        {
            case "integer":
                Min = Integer("min", int.MinValue, int.MinValue, int.MaxValue);
                Max = Integer("max", int.MaxValue, int.MinValue, int.MaxValue);
                break;
            case "angle":
            case "distance":
            case "real":
                double lo = kind == "real" ? -1e12 : 0, hi = kind == "angle" ? 360 : 1e12;
                Min = Number("min", lo); Max = Number("max", hi);
                if (Min < lo || Max > hi) throw InputFault.Invalid("上下限超出输入类型范围。");
                break;
            case "string":
                if (args.Remove("allow_spaces", out var spaces))
                    Spaces = spaces.ValueKind switch
                    {
                        JsonValueKind.True => true,
                        JsonValueKind.False => false,
                        _ => throw InputFault.Invalid("allow_spaces 须为布尔值。")
                    };
                MaxLength = Integer("max_length", 1024, 1, 4096);
                break;
            case "keyword":
                if (!args.Remove("keywords", out var keys) || keys.ValueKind != JsonValueKind.Array ||
                    keys.GetArrayLength() is < 1 or > 32) throw InputFault.Invalid("请给出 1～32 个关键字。");
                Keywords = keys.EnumerateArray().Select(k => StringValue(k, 32, false)).ToArray();
                if (Keywords.Distinct(StringComparer.OrdinalIgnoreCase).Count() != Keywords.Length ||
                    Keywords.Any(k => !k.All(char.IsLetterOrDigit) || !char.IsLetter(k[0])))
                    throw InputFault.Invalid("关键字须以字母或汉字开头，仅允许文字、数字且不可重复。");
                break;
            case "selection":
                Min = Integer("min", 1, 1, 10000);
                Max = Integer("max", 10000, 1, 10000);
                break;
        }
        if (Min > Max) throw InputFault.Invalid("最小值大于最大值。");
        if (args.Remove("default", out var value))
        {
            if (kind == "two_points")
            {
                if (value.ValueKind != JsonValueKind.Array || value.GetArrayLength() != 2)
                    throw InputFault.Invalid("两点默认值必须包含两个三维点。");
                defaults[0] = Point(value[0]); defaults[1] = Point(value[1]);
            }
            else
            {
                object parsed = kind switch
                {
                    "point" => Point(value),
                    "integer" when value.ValueKind == JsonValueKind.Number && value.TryGetInt32(out int n) => n,
                    "distance" or "angle" or "real" => Finite(value),
                    "string" or "keyword" => StringValue(value, MaxLength, Spaces),
                    _ => throw InputFault.Invalid("不支持该默认值。")
                };
                try { defaults[0] = Validate(parsed); }
                catch (InputFault) { throw InputFault.Invalid("默认值不符合输入约束。"); }
            }
        }
        if (args.Count > 0) throw InputFault.Invalid("存在不适用的输入选项。");
    }

    private static string StringValue(JsonElement item, int limit, bool spaces)
    {
        if (item.ValueKind != JsonValueKind.String || item.GetString() is not { } s ||
            string.IsNullOrWhiteSpace(s) || s.Length > limit || s.Any(char.IsControl) || (!spaces && s.Any(char.IsWhiteSpace)))
            throw InputFault.Invalid("文字为空、过长或包含不允许的字符。");
        return s;
    }

    private static double Finite(JsonElement item)
    {
        if (item.ValueKind == JsonValueKind.Number && item.TryGetDouble(out var d) &&
            double.IsFinite(d) && Math.Abs(d) <= 1e12) return d;
        throw InputFault.Invalid("要求绝对值不超过 1e12 的有限数值。");
    }

    private static double[] Point(JsonElement item) =>
        item.ValueKind == JsonValueKind.Array && item.GetArrayLength() == 3
            ? item.EnumerateArray().Select(Finite).ToArray() : throw InputFault.Invalid("请提供 WCS 三维点。");

    internal string Message(int index)
    {
        string hint = defaults[index] switch
        {
            null => "",
            double[] xyz => " <" + string.Join(",", xyz.Select(x => x.ToString("G", CultureInfo.InvariantCulture))) + ">",
            var v => " <" + Convert.ToString(v, CultureInfo.InvariantCulture) + ">"
        };
        return "\nGcadAI " + messages[index] + hint + "（Esc 取消） ";
    }

    internal object Default(int index) => defaults[index] ?? throw new InputFault("INPUT_REQUIRED", "未提供输入值。");

    internal object Validate(object value)
    {
        bool Valid(double n) => double.IsFinite(n) && n >= Min && n <= Max;
        bool pass = Kind switch
        {
            "point" or "two_points" => value is double[] { Length: 3 } xyz && xyz.All(x => double.IsFinite(x) && Math.Abs(x) <= 1e12),
            "integer" => value is int i && Valid(i),
            "real" or "angle" or "distance" => value is double d && Valid(d),
            "string" => value is string s && !string.IsNullOrWhiteSpace(s) && s.Length <= MaxLength &&
                !s.Any(char.IsControl) && (Spaces || !s.Any(char.IsWhiteSpace)),
            "keyword" => value is string key && Keywords.Contains(key, StringComparer.OrdinalIgnoreCase),
            "selection" => value is string[] handles && Valid(handles.Length) && handles.Distinct().Count() == handles.Length,
            "entity" => value is string handle && handle.Length > 0,
            _ => false
        };
        if (!pass) throw new InputFault("OUT_OF_RANGE", "输入值或选择数量不符合约束。");
        return Kind == "keyword" ? Keywords.First(k => k.Equals((string)value, StringComparison.OrdinalIgnoreCase)) : value;
    }
}

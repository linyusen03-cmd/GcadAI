using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace GcadAI.Protocol;

internal sealed class Rejection(string code, string message) : Exception(message)
{
    public string Code { get; } = code;

    public static void Require(bool condition, string code, string message)
    {
        if (!condition) throw new Rejection(code, message);
    }
}

internal sealed record Target(string SessionId, string DocumentId, string ExpectedPath, string Space, long ActivationId);
internal sealed record Coordinates(string Frame, string Unit, string AngleUnit);
internal sealed record Operation(
    string Id, string Op, string Layer,
    double[]? Start = null, double[]? End = null, string? Handle = null,
    double[]? ExpectedStart = null, double[]? ExpectedEnd = null,
    double[]? A = null, double[]? B = null, double[]? LinePoint = null,
    string? Style = null, double? Scale = null);

internal sealed record Request(
    int Version, string RequestId, string Action,
    Target? Target = null, Coordinates? Coordinates = null, Operation[]? Operations = null,
    string? ValidationId = null, string[]? Handles = null, double[]? Window = null,
    string? Kind = null, string? SessionId = null, string? ReferenceId = null, string? Receipt = null)
{
    public bool Mutates => Action is "apply" or "undo";
    public bool Retain => Mutates || Action is "prompt" or "preview";
    public string Fingerprint() => Wire.Digest(this);
    public string PlanDigest() => Wire.Digest(new { Target, Coordinates, Operations });
}

internal sealed record Response(
    string RequestId, string SessionId, int ProcessId, string? DocumentId, string? ExpectedPath,
    string Action, bool Ok, string Code, string Message, bool? Committed, object? Data = null)
{
    public long? ActivationId { get; init; }
    public string? Space { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool Replayed { get; init; }
    public int Version => Wire.Version;
    public string Channel => "dotnet";
    public bool Saved => false;
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? Receipt { get; init; }
}

internal sealed record Identity(string SessionId, int ProcessId, string[] TestPaths)
{
    public bool AllowsTest(string path) => TestPaths.Contains(path, StringComparer.OrdinalIgnoreCase);

    public Response Reply(Request request, object? data = null, bool? committed = false,
        string code = "OK", string message = "") =>
        new(request.RequestId, SessionId, ProcessId, request.Target?.DocumentId,
            request.Target?.ExpectedPath, request.Action, code == "OK", code, message, committed, data)
        {
            ActivationId = request.Target?.ActivationId,
            Space = request.Target?.Space
        };
}

internal static class Wire
{
    public const int Version = 2;
    public const int MaxBytes = 131072;
    public const int MaxOperations = 32;
    public static readonly string[] Actions = ["discover", "status", "documents", "capabilities",
        "query", "verify", "prompt", "validate", "apply", "undo", "preview", "request_status", "cancel", "acknowledge", "verification_failed"];

    public static readonly JsonSerializerOptions Json = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
        MaxDepth = 16
    };

    public static string Digest<T>(T value) =>
        Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(value, Json)));

    public static bool IsId(string? id) => id is { Length: > 0 and <= 80 }
        && id.All(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_' or '.');

    public static bool IsHandle(string? value) => value is { Length: > 0 and <= 16 }
        && value[0] != '0' && value.All(char.IsAsciiHexDigit);

    public static Request Parse(ReadOnlyMemory<byte> bytes)
    {
        using var doc = JsonDocument.Parse(bytes, new JsonDocumentOptions { MaxDepth = 16 });
        return Parse(doc.RootElement);
    }

    public static Request Parse(JsonElement root)
    {
        RejectAmbiguous(root);
        var request = root.Deserialize<Request>(Json)
            ?? throw new Rejection("BAD_REQUEST", "需要请求对象。");
        Rejection.Require(request.Version == Version, "BAD_VERSION", "请使用匹配的 v2 客户端。");
        Rejection.Require(IsId(request.RequestId), "BAD_REQUEST", "无效请求编号。");
        Rejection.Require(Actions.Contains(request.Action), "UNSUPPORTED", "未开放此操作。");

        string[] fields = request.Action switch
        {
            "query" or "verify" => ["target", "handles"],
            "validate" => ["target", "coordinates", "operations"],
            "apply" => ["target", "coordinates", "operations", "validationId"],
            "undo" => ["target", "referenceId"],
            "prompt" => ["target", "kind"],
            "preview" => ["target", "coordinates", "window"],
            "request_status" or "cancel" => ["sessionId", "referenceId"],
            "acknowledge" or "verification_failed" => ["sessionId", "referenceId", "receipt"],
            _ => []
        };
        foreach (var field in root.EnumerateObject())
        {
            Rejection.Require(field.Name is "version" or "requestId" or "action" || fields.Contains(field.Name),
                "BAD_REQUEST", "操作包含无关字段。");
        }
        if (fields.Contains("target"))
        {
            var t = request.Target;
            Rejection.Require(t is not null && IsId(t.SessionId) && IsId(t.DocumentId)
                && t.ExpectedPath is { Length: > 0 and <= 512 } && Path.IsPathFullyQualified(t.ExpectedPath)
                && t.ActivationId is > 0 and <= 9007199254740991 && t.Space is "model" or "layout",
                "BAD_TARGET", "缺少有效的文档标识、激活序号、空间或完整路径。");
        }
        if (fields.Contains("coordinates"))
        {
            Rejection.Require(request.Coordinates is { Frame: "WCS", Unit: "mm" or "m", AngleUnit: "deg" },
                "BAD_COORDINATES", "需提供 WCS、图纸单位 mm 或 m、角度单位 deg。");
        }
        if (fields.Contains("referenceId"))
        {
            Rejection.Require((request.Action == "undo" || IsId(request.SessionId)) && IsId(request.ReferenceId)
                && request.ReferenceId != request.RequestId, "BAD_REQUEST", "需指定原会话和原请求编号。");
        }
        if (request.Action == "prompt")
            Rejection.Require(request.Kind is "point" or "twoPoints", "UNSUPPORTED", "M1 支持单点或两点。");
        if (request.Action is "acknowledge" or "verification_failed")
            Rejection.Require(IsId(request.Receipt), "BAD_RECEIPT", "缺少写入回执。");
        if (request.Action == "apply")
            Rejection.Require(IsId(request.ValidationId), "NEED_VALIDATION", "需先完成预检。");
        if (request.Action == "verify" || request.Handles != null)
            Rejection.Require(request.Handles is { Length: > 0 and <= 64 } handles && handles.All(IsHandle)
                && handles.Distinct(StringComparer.OrdinalIgnoreCase).Count() == handles.Length,
                "BAD_HANDLES", "需提供 1 到 64 个互异的十六进制 Handle。");
        if (request.Action == "preview")
            Rejection.Require(request.Window is { Length: 4 } w && w.All(IsCoordinate)
                && w[2] - w[0] > 1e-6 && w[3] - w[1] > 1e-6, "BAD_WINDOW", "窗口应为有序的 WCS 矩形。");
        if (request.Action is "apply" or "validate")
            ValidateOperations(request.Operations);
        return request;
    }

    private static void RejectAmbiguous(JsonElement element)
    {
        if (element.ValueKind == JsonValueKind.Object)
        {
            var fields = new HashSet<string>(StringComparer.Ordinal);
            foreach (var p in element.EnumerateObject())
            {
                Rejection.Require(fields.Add(p.Name), "BAD_REQUEST", "JSON 字段重名。");
                RejectAmbiguous(p.Value);
            }
        }
        else if (element.ValueKind == JsonValueKind.Array)
        {
            foreach (var item in element.EnumerateArray()) RejectAmbiguous(item);
        }
        else if (element.ValueKind == JsonValueKind.Null)
            throw new Rejection("BAD_REQUEST", "可选字段不使用时应省略。");
    }

    private static bool IsCoordinate(double n) => double.IsFinite(n) && Math.Abs(n) <= 1e10;

    private static bool Point(double[]? point) => point is { Length: 3 } && point.All(IsCoordinate)
        && point[2] == 0;

    private static bool Segment(double[]? start, double[]? end) => Point(start) && Point(end)
        && double.Hypot(end![0] - start![0], end[1] - start[1]) > 1e-7;

    private static bool Name(string? s) => s is { Length: > 0 and <= 255 } && !s.Any(char.IsControl)
        && !string.IsNullOrWhiteSpace(s);

    private static void ValidateOperations(Operation[]? operations)
    {
        if (operations is not { Length: > 0 and <= MaxOperations })
            throw new Rejection("BATCH_LIMIT", $"批次须有 1 到 {MaxOperations} 项，不自动拆分。");
        var ids = new HashSet<string>(StringComparer.Ordinal);
        var handles = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var op in operations)
        {
            Rejection.Require(IsId(op.Id) && ids.Add(op.Id) && Name(op.Layer),
                "BAD_OPERATION", "操作编号或图层无效，或编号重复。");
            bool hasLine = op.Start != null || op.End != null;
            bool hasEdit = op.Handle != null || op.ExpectedStart != null || op.ExpectedEnd != null;
            bool hasDimension = op.A != null || op.B != null || op.LinePoint != null || op.Style != null
                || op.Scale != null;
            bool valid = op.Op switch
            {
                "line" => !hasEdit && !hasDimension && Segment(op.Start, op.End),
                "setLine" => !hasDimension && IsHandle(op.Handle) && handles.Add(op.Handle!)
                    && Segment(op.Start, op.End) && Segment(op.ExpectedStart, op.ExpectedEnd),
                "dimAligned" => !hasLine && !hasEdit && Name(op.Style) && Segment(op.A, op.B)
                    && Point(op.LinePoint) && (op.Scale is null or (> 0 and <= 10000))
                    && Math.Abs((op.B![0] - op.A![0]) * (op.LinePoint![1] - op.A[1])
                        - (op.B[1] - op.A[1]) * (op.LinePoint[0] - op.A[0])) > 1e-9,
                _ => throw new Rejection("UNSUPPORTED", $"操作 {op.Id} 类型未实现。")
            };
            Rejection.Require(valid, "BAD_GEOMETRY", $"操作 {op.Id} 的参数无效或目标重复。M1 使用 WCS XY 平面，Z=0。");
        }
    }
}

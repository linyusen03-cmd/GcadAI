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
internal sealed record Approval(string Decision, string ExpectedPath, string Method, string ValidationId, string PreviewDigest);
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
    string? Kind = null, string? SessionId = null, string? ReferenceId = null, string? Receipt = null,
    string? Method = null, JsonElement? Args = null, long? Since = null, JsonElement? Options = null,
    Approval? Approval = null)
{
    public bool Mutates => Action is "apply" or "undo";
    public bool FileOperation => Method is "save" or "save_as" or "export_selection" or "export_dxf" or "export_wmf" or "plot_pdf";
    public bool Retain => Mutates || Action is "prompt" or "preview" or "export_copy" or "document";
    public bool PaperWrite => Method is "create_table" or "update_table" or "copy_table" or "trim_table" or "update_viewport" or "plot_pdf";
    public string Fingerprint() => Wire.Digest(this);
    public bool BoundRead => Action is "read" or "subscribe" or "changes";
    public string PlanDigest() => Wire.Digest(new { Target, Coordinates, Operations, Method, Args });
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
    public bool? Saved { get; init; } = false;
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? Receipt { get; init; }
}

internal sealed record Identity(string SessionId, int ProcessId, string[] TestPaths, bool Controlled = false)
{
    public string? ClientDirectory { get; init; }
    public bool AllowsTest(string path) => TestPaths.Contains(path, StringComparer.OrdinalIgnoreCase);
    public bool AllowsDrawing(string path) => Controlled
        ? TestPaths.Length == 0 && Path.IsPathFullyQualified(path)
            && string.Equals(Path.GetExtension(path), ".dwg", StringComparison.OrdinalIgnoreCase)
        : AllowsTest(path);

    public Response Reply(Request request, object? data = null, bool? committed = false,
        string code = "OK", string message = "") =>
        new(request.RequestId, SessionId, ProcessId, request.Target?.DocumentId,
            request.Target?.ExpectedPath, request.Action, code == "OK", code, message, committed, data)
        {
            ActivationId = request.Target?.ActivationId,
            Saved = request.Action == "apply" && request.FileOperation && committed != false
                ? (code == "OK" && committed == true ? true : null) : false,
            Space = request.Target?.Space
        };
}

internal static class Wire
{
    public const int Version = 2;
    public const int MaxBytes = 16 * 1024 * 1024;
    public const int MaxOperations = 32;
    public static readonly string[] Reads = ["get_layers", "get_selection", "query_entities", "verify_entities",
        "read_block", "catalog", "read_group", "inspect_shared_block", "read_table", "read_viewports", "plot_catalog"];
    public static readonly string[] DocumentMethods = ["activate_document", "open_read_only", "restore_document"];
    public static readonly string[] Writes = ["create_entities_batch", "update_entities_batch",
        "create_layers_batch", "update_layers_batch", "create_group", "update_group", "isolate_block",
        "update_shared_definition", "erase_markers", "erase_entities", "save", "save_as",
        "create_table", "update_table", "copy_table", "trim_table",
        "create_block", "copy_block", "switch_blocks", "reassociate_dimension", "rename_block", "export_selection",
        "update_viewport",
        "export_dxf", "export_wmf",
        "plot_pdf"];
    public static readonly string[] ApprovalMethods = ["erase_entities", "update_shared_definition", "save", "save_as", "trim_table",
        "reassociate_dimension", "rename_block", "export_selection",
        "export_dxf", "export_wmf",
        "plot_pdf"];
    public static readonly string[] Prompts = ["point", "twoPoints", "two_points", "angle", "distance",
        "integer", "real", "string", "keyword", "entity", "selection"];
    public static readonly string[] Actions = ["discover", "status", "documents", "capabilities",
        "read", "subscribe", "changes", "export_copy", "document",
        "query", "verify", "prompt", "validate", "apply", "undo", "preview", "request_status", "cancel", "acknowledge", "verification_failed"];

    public static readonly JsonSerializerOptions Json = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
        MaxDepth = 32
    };

    public static string Digest<T>(T value) =>
        Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(value, Json)));

    public static bool IsId(string? id) => id is { Length: > 0 and <= 80 }
        && id.All(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_' or '.');

    public static bool IsHandle(string? value) => value is { Length: > 0 and <= 16 }
        && value[0] != '0' && value.All(char.IsAsciiHexDigit);

    public static Request Parse(ReadOnlyMemory<byte> bytes)
    {
        using var doc = JsonDocument.Parse(bytes, new JsonDocumentOptions { MaxDepth = Json.MaxDepth });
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
            "read" or "document" => ["target", "method", "args"],
            "export_copy" => ["target", "method", "args"],
            "subscribe" => ["target"],
            "changes" => ["target", "since"],
            "validate" => ["target", "coordinates", "operations", "method", "args"],
            "apply" => ["target", "coordinates", "operations", "method", "args", "validationId", "approval"],
            "undo" => ["target", "referenceId"],
            "prompt" => ["target", "kind", "options"],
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
            Rejection.Require(request.Kind != null && Prompts.Contains(request.Kind)
                && request.Options is null or { ValueKind: JsonValueKind.Object }, "UNSUPPORTED", "无效输入类型或选项。");
        if (request.Action == "changes")
            Rejection.Require(request.Since is >= 0 and <= 9007199254740991, "BAD_CURSOR", "请提供有效的变化序号。");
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
        if (request.Action is "read" or "export_copy" or "document" || request.Method != null || request.Args.HasValue)
        {
            string[] methods = request.Action switch
            {
                "read" => Reads,
                "document" => DocumentMethods,
                "export_copy" => ["frame_copy"],
                _ => Writes
            };
            Rejection.Require(request.Method != null && methods.Contains(request.Method) && request.Operations == null,
                "BAD_METHOD", "方法不支持或批次格式冲突。");
            Rejection.Require(request.Args is { ValueKind: JsonValueKind.Object } args
                && args.TryGetProperty("document_id", out var docId) && docId.ValueKind == JsonValueKind.String
                && docId.GetString() == request.Target!.DocumentId
                && args.TryGetProperty("space", out var space) && space.ValueKind == JsonValueKind.String
                && !string.IsNullOrWhiteSpace(space.GetString())
                && args.TryGetProperty("if_revision", out var revision) && revision.ValueKind == JsonValueKind.Number
                && revision.TryGetInt64(out long v) && v is >= 0 and <= 9007199254740991,
                "BAD_TARGET", "方法需要相同的文档、明确的空间及有效内容版本。");
        }
        else if (request.Action is "apply" or "validate")
            ValidateOperations(request.Operations);
        if (request.Approval is { } grant)
            Rejection.Require(request.Action == "apply" && ApprovalMethods.Contains(request.Method)
                && grant.Decision == "approve_once" && grant.Method == request.Method
                && grant.ExpectedPath == request.Target?.ExpectedPath && grant.ValidationId == request.ValidationId
                && grant.PreviewDigest is { Length: 64 } && grant.PreviewDigest.All(char.IsAsciiHexDigit),
                "APPROVAL_MISMATCH", "单次授权必须明确对应本次图纸、操作和预检。");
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

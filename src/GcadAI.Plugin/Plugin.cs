using System.Diagnostics;
using System.Reflection;
using System.Text.Json;
using GcadAI.Core;
using GcadAI.GstarCAD;
using GcadAI.Protocol;
using Gssoft.Gscad.Runtime;
using App = Gssoft.Gscad.ApplicationServices.Core.Application;
using Exception = System.Exception;

[assembly: ExtensionApplication(typeof(GcadAI.Plugin.Extension))]
[assembly: CommandClass(typeof(GcadAI.Plugin.Commands))]

namespace GcadAI.Plugin;

public sealed class Extension : IExtensionApplication
{
    internal static string? Version => typeof(Extension).Assembly
        .GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion;
    private static readonly object LogGate = new();
    private static string? _logFile;
    private static PipeServer? _server;
    private static CadDispatcher? _dispatcher;

    public void Initialize()
    {
        try
        {
            if (_dispatcher != null) return;
            var dll = new FileInfo(typeof(Extension).Assembly.Location);
            var release = dll.Directory!;
            if (release.Parent?.Name != "artifacts" || !release.Name.StartsWith("m1-", StringComparison.Ordinal))
                throw new InvalidOperationException("请从项目 artifacts 下的 M1 测试包加载。");
            string root = release.Parent.Parent!.FullName;
            string path = Path.Combine(root, "sandbox", "rack-demo.dwg");
            var host = new Identity(Guid.NewGuid().ToString("N"), Environment.ProcessId, path);
            _logFile = Path.Combine(root, "logs", $"{host.ProcessId}-{host.SessionId}.jsonl");
            Directory.CreateDirectory(Path.GetDirectoryName(_logFile)!);
            if (FileVersionInfo.GetVersionInfo(Environment.ProcessPath!).FileVersion != "26.2.0.1226"
                || !string.Equals(Path.GetFileName(Environment.ProcessPath), "gcad.exe", StringComparison.OrdinalIgnoreCase)
                || !Environment.Is64BitProcess)
                throw new InvalidOperationException("宿主不是已核对的浩辰 CAD 2026 x64 版本。");

            // Read once at NETLOAD. A failed inspection binding must never fall back to sandbox mode.
            string scopePath = Path.Combine(release.FullName, "inspect.local");
            string? inspectionPath = null;
            if (File.Exists(scopePath))
            {
                var scope = JsonSerializer.Deserialize<InspectionScope>(File.ReadAllText(scopePath), Wire.Json)
                    ?? throw new InvalidDataException("缺少本次只读接入范围。");
                var doc = App.DocumentManager.MdiActiveDocument
                    ?? throw new InvalidOperationException("没有活动文档。");
                using var process = Process.GetCurrentProcess();
                inspectionPath = scope.Bind(process.Id, process.StartTime.ToUniversalTime().Ticks,
                    App.GetSystemVariable("DWGTITLED"), doc.Name, doc.Database.Filename);
            }
            var broker = new Broker(host, inspectionOnly: inspectionPath != null);
            _dispatcher = new CadDispatcher(broker, root, Log, inspectionPath);
            _dispatcher.Attach();
            _server = new PipeServer(broker, Log);
            Log("initialized", new
            {
                host.ProcessId,
                host.SessionId,
                host.SandboxPath,
                broker.InspectionOnly,
                version = Version,
                runtime = Environment.Version.ToString(),
                thread = Environment.CurrentManagedThreadId
            });
            Tell(broker.InspectionOnly
                ? "GcadAI 已只读接入当前 DWG，切图即失效。使用 GCADAISTOP 可停用本次服务。"
                : "GcadAI M1 已初始化，仅限专用测试图。使用 GCADAISTOP 可停用本次服务。");
        }
        catch (Exception error)
        {
            Log("init_failed", new { error.Message, error.StackTrace });
            Stop();
            Tell($"GcadAI 启动失败，服务未开放。{error.Message}");
        }
    }

    public void Terminate() => Stop();

    internal static void Stop()
    {
        var dispatcher = _dispatcher;
        _dispatcher = null;
        try { _server?.Stop(); }
        catch (Exception e) { Log("pipe_stop_error", new { e.Message }); }
        _server = null;
        try { dispatcher?.Detach(); }
        catch (Exception e) { Log("detach_error", new { e.Message }); }
        Log("stopped", new { });
    }

    internal static void Execute(string name)
    {
        try { _dispatcher?.ExecuteScheduled(name); }
        catch (Exception e) { Log("command_error", new { e.Message, e.StackTrace }); }
    }

    private static void Tell(string message)
    {
        try { App.DocumentManager.MdiActiveDocument?.Editor.WriteMessage("\n" + message + "\n"); }
        catch (Exception e) { Log("message_error", new { e.Message }); }
    }

    private static void Log(string kind, object detail)
    {
        try
        {
            if (_logFile == null) return;
            string record = JsonSerializer.Serialize(new { utc = DateTime.UtcNow, channel = "dotnet", kind, detail }, Wire.Json);
            lock (LogGate) File.AppendAllText(_logFile, record + "\n");
        }
        catch (Exception) { /* Host shutdown and logging failures must not escape into the host. */ }
    }
}

public static class Commands
{
    private const CommandFlags Flags = CommandFlags.Modal | CommandFlags.NoBlockEditor | CommandFlags.NoHistory;

    [CommandMethod(CadDispatcher.ApplyCommand, Flags)]
    public static void Apply() => Extension.Execute(CadDispatcher.ApplyCommand);

    [CommandMethod(CadDispatcher.InputCommand, Flags | CommandFlags.NoUndoMarker)]
    public static void Input() => Extension.Execute(CadDispatcher.InputCommand);

    [CommandMethod(CadDispatcher.UndoCommand, Flags | CommandFlags.NoUndoMarker)]
    public static void Undo() => Extension.Execute(CadDispatcher.UndoCommand);

    [CommandMethod(CadDispatcher.PreviewCommand, Flags | CommandFlags.NoUndoMarker)]
    public static void Preview() => Extension.Execute(CadDispatcher.PreviewCommand);

    [CommandMethod("GCADAISTOP", Flags | CommandFlags.NoUndoMarker)]
    public static void Stop() => Extension.Stop();
}

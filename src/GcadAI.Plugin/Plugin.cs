using System.Diagnostics;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text.Json;
using GcadAI.Core;
using GcadAI.GstarCAD;
using GcadAI.Protocol;
using Gssoft.Gscad.Runtime;
using App = Gssoft.Gscad.ApplicationServices.Core.Application;
using Exception = System.Exception;

#if GCADAI_CONTROLLED && (GCADAI_LAB_IO || GCADAI_ERASE_TEST)
#error A controlled release cannot include Lab I/O or erase routines.
#endif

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
#if GCADAI_CONTROLLED
            // The distribution is a single DLL. Its location never grants Lab privileges.
            bool lab = false;
            string root = "";
#else
            bool lab = release.Name == "lab" && release.Parent?.Parent?.Name == "m2"
                && release.Parent.Parent.Parent?.Name == "sandbox";
#if GCADAI_LAB_IO
            if (!lab) throw new InvalidOperationException("此构建仅限已绑定的独立 Lab 进程。");
#endif
            if (!lab && (release.Parent?.Name != "artifacts" || !release.Name.StartsWith("m2-", StringComparison.Ordinal)))
                throw new InvalidOperationException("请从项目 artifacts 下的 M2 包加载。");
            string root = (lab ? release.Parent!.Parent!.Parent!.Parent! : release.Parent!.Parent!).FullName;
#endif
            using var process = Process.GetCurrentProcess();
            string session = Guid.NewGuid().ToString("N");
            if (FileVersionInfo.GetVersionInfo(Environment.ProcessPath!).FileVersion != "26.2.0.1226"
                || !string.Equals(Path.GetFileName(Environment.ProcessPath), "gcad.exe", StringComparison.OrdinalIgnoreCase)
                || !Environment.Is64BitProcess)
                throw new InvalidOperationException("宿主不是已核对的浩辰 CAD 2026 x64 版本。");

#if GCADAI_CONTROLLED
            root = PortableRuntime.Prepare(typeof(Extension).Assembly);
#endif
            _logFile = Path.Combine(root, "logs", $"{process.Id}-{session}.jsonl");
            Directory.CreateDirectory(Path.GetDirectoryName(_logFile)!);
            var fixtures = lab ? new FixtureScope(root, release.FullName, process.Id, process.StartTime.ToUniversalTime().Ticks) : null;
            string scopePath = Path.Combine(release.FullName, "inspect.local");
            string? inspectionPath = null;
            if (File.Exists(scopePath))
            {
                var scope = JsonSerializer.Deserialize<InspectionScope>(File.ReadAllText(scopePath), Wire.Json)
                    ?? throw new InvalidDataException("缺少本次只读接入范围。");
                var doc = App.DocumentManager.MdiActiveDocument
                    ?? throw new InvalidOperationException("没有活动文档。");
                if (lab) throw new InvalidDataException("拒绝混用只读绑定和测试配置。");
                inspectionPath = scope.Bind(process.Id, process.StartTime.ToUniversalTime().Ticks,
                    App.GetSystemVariable("DWGTITLED"), doc.Name, doc.Database.Filename);
            }
            bool controlled = false;
#if GCADAI_CONTROLLED
            controlled = inspectionPath == null;
#endif
            var host = new Identity(session, process.Id, fixtures?.Paths ?? [], controlled)
            {
#if GCADAI_CONTROLLED
                ClientDirectory = root
#endif
            };
            var broker = new Broker(host, inspectionOnly: fixtures == null && !controlled, extended: inspectionPath == null,
                scope: fixtures);
            _dispatcher = new CadDispatcher(broker, root, Log, fixtures, inspectionPath);
            _dispatcher.Attach();
            _server = new PipeServer(broker, Log, wake: CreateWakeup());
            Log("initialized", new
            {
                host.ProcessId,
                host.SessionId,
                host.TestPaths,
                host.Controlled,
                host.ClientDirectory,
                broker.InspectionOnly,
                version = Version,
                runtime = Environment.Version.ToString(),
                thread = Environment.CurrentManagedThreadId
            });
            Tell(inspectionPath != null ? "GcadAI M2 单图只读，切图即失效。"
                : controlled ? $"GcadAI M2.6 单 DLL 受控读写已就绪。保存、删除和共享块修改需逐次授权。GCADAISTOP 可停用服务。\n本机客户端 {Path.Combine(root, "gcadai.exe")}"
                : broker.InspectionOnly
                    ? "GcadAI M2 已就绪，可切换当前图纸。只读接入，GCADAISTOP 可停用服务。"
                    : "GcadAI M2 隔离试验已就绪，仅允许专用测试副本。GCADAISTOP 可停用服务。");
        }
        catch (Exception error)
        {
            Log("init_failed", new { error.Message, error.StackTrace });
            Stop();
            Tell($"GcadAI 启动失败，服务未开放。{error.Message}");
        }
    }

    public void Terminate() => Stop();

    [DllImport("user32.dll", ExactSpelling = true)]
    private static extern bool PostMessageW(IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam);

    // Capture the native handle on the UI thread. WM_NULL wakes the event loop without sending input.
    private static Action? CreateWakeup()
    {
        try
        {
            var handle = App.MainWindow.Handle;
            return handle == IntPtr.Zero ? null : () => PostMessageW(handle, 0, IntPtr.Zero, IntPtr.Zero);
        }
        catch (Exception e) { Log("wake_disabled", new { e.Message }); return null; }
    }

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
    // Keep the user's pickfirst set when invoking a native preview or an unrelated
    // command. No write plan resolves its targets from the current selection.
    private const CommandFlags Flags = CommandFlags.Modal | CommandFlags.NoBlockEditor | CommandFlags.NoHistory
        | CommandFlags.Redraw | CommandFlags.UsePickSet;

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

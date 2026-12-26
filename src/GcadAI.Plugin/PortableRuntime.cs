#if GCADAI_CONTROLLED
using System.Reflection;

namespace GcadAI.Plugin;

// Install data only. No client process, interpreter, registry entry, PATH
// modification, network access or startup task is created by the CAD host.
internal static class PortableRuntime
{
    private const string Prefix = "Portable/";

    internal static string Prepare(Assembly assembly)
    {
        var parent = Environment.GetEnvironmentVariable("GCADAI_PORTABLE_HOME");
        if (string.IsNullOrEmpty(parent))
            parent = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "GcadAI", "portable");
        if (!Path.IsPathFullyQualified(parent) || parent.StartsWith(@"\\", StringComparison.Ordinal))
            throw new InvalidDataException("客户端缓存需要本地绝对路径。");
        string root = Path.Combine(Path.GetFullPath(parent), assembly.ManifestModule.ModuleVersionId.ToString("N"));
        var names = assembly.GetManifestResourceNames().Where(n => n.StartsWith(Prefix, StringComparison.Ordinal)).ToHashSet();
        foreach (string required in new[] { "gcadai.exe", "scripts/gcad.py", "scripts/probe.py",
            "src/gcadai-python/gcadai/client.py", "adapters/gcadai-mcp/server.py", "adapters/gcadai-mcp/tools_v2.py" })
            if (!names.Contains(Prefix + required)) throw new InvalidDataException("缺少内嵌客户端 " + required);

        EnsureFolder(root);
        using var gate = new Mutex(false, @"Local\GcadAI-prepare-" + assembly.ManifestModule.ModuleVersionId.ToString("N"));
        try
        {
            if (!gate.WaitOne(TimeSpan.FromSeconds(2))) throw new IOException("另一个浩辰进程正在准备客户端。");
        }
        catch (AbandonedMutexException) { /* Recheck every file after interrupted initialization. */ }
        try
        {
            foreach (string name in names.Order(StringComparer.Ordinal))
            {
                string relative = name[Prefix.Length..];
                if (relative.Contains('\\') || relative.Contains(':') || relative.Split('/').Any(s => s is "" or "." or ".."))
                    throw new InvalidDataException("内嵌资源路径错误。");
                string path = Path.Combine(root, relative.Replace('/', Path.DirectorySeparatorChar));
                EnsureFolder(Path.GetDirectoryName(path)!);
                using var source = assembly.GetManifestResourceStream(name)!;
                if (source.Length is <= 0 or > 4194304) throw new InvalidDataException("客户端资源长度异常。");
                byte[] content = new byte[source.Length];
                source.ReadExactly(content);
                if (!File.Exists(path))
                {
                    string pending = path + "." + Guid.NewGuid().ToString("N") + ".pending";
                    using (var file = new FileStream(pending, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                        file.Write(content);
                    File.Move(pending, path, false);
                }
                var actual = new FileInfo(path);
                if (actual.Attributes.HasFlag(FileAttributes.ReparsePoint) || actual.Length != content.Length ||
                    !File.ReadAllBytes(path).AsSpan().SequenceEqual(content))
                    throw new InvalidDataException("缓存文件与本版资源不符，未覆盖。请保留现场并核查 " + path);
            }
            EnsureFolder(Path.Combine(root, "logs"));
            EnsureFolder(Path.Combine(root, "sandbox", "previews"));
            return root;
        }
        finally { gate.ReleaseMutex(); }
    }

    private static void EnsureFolder(string path)
    {
        var dir = new DirectoryInfo(path);
        if (dir.Parent != null) EnsureFolder(dir.Parent.FullName);
        if (!dir.Exists) dir.Create();
        if (dir.Attributes.HasFlag(FileAttributes.ReparsePoint))
            throw new IOException("缓存目录不能使用重解析点。");
    }
}
#endif

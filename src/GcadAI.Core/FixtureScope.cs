using System.Security.Cryptography;
using System.Text.Json;
using GcadAI.Protocol;

namespace GcadAI.Core;

/// <summary>Only a dedicated copy under sandbox/m2 can opt into fixture commands.</summary>
internal sealed class FixtureScope
{
    private const string Template = "7B84A7298D7798465015FD8AEDC5214A056B885D93C7FA2F748FBDAA5706FF54";
    private sealed record Settings(int Pid, long StartTicks, string Token, Dictionary<string, string> Drawings);
    private readonly Dictionary<string, string> _digests = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, string> _paths;
    public string[] Paths => _paths.Values.ToArray();
    public string First => _paths["A"];
    public string? IsolationPath { get; }
    public string? SharedPath { get; }
    public string? ErasePath { get; }
    public string? CopySource { get; }
    public string? CopyDestination { get; }

    public FixtureScope(string root, string labPath, int pid, long startTicks)
    {
        var parent = Directory.GetParent(labPath) ?? throw new InvalidDataException("缺少隔离目录。");
        var expected = Path.Combine(root, "sandbox", "m2", parent.Name, "lab");
        if (!string.Equals(labPath, expected, StringComparison.OrdinalIgnoreCase)
            || !Wire.IsId(parent.Name) || parent.Name.Contains('.'))
            throw new InvalidDataException("隔离目录不符合要求。");
        var config = Path.Combine(labPath, "lab.json");
        NoLinks(root, config);
        var scope = JsonSerializer.Deserialize<Settings>(File.ReadAllText(config), Wire.Json)
            ?? throw new InvalidDataException("测试会话清单为空。");
        if (scope.Pid != pid || scope.StartTicks != startTicks
            || scope.Token is not { Length: 64 } || !scope.Token.All(char.IsAsciiHexDigit))
            throw new Rejection("STALE_SESSION", "测试进程与清单不符。");
        if (scope.Drawings == null || !scope.Drawings.ContainsKey("A") || scope.Drawings.Count > 8)
            throw new InvalidDataException("测试图清单不完整。");
        _paths = new(StringComparer.Ordinal);
        foreach (var (key, path) in scope.Drawings)
        {
            if (key.Length != 1 || !char.IsAsciiLetterUpper(key[0]) || path == null
                || path.Replace('/', '\\') != Path.Combine(key, "同名测试.dwg"))
                throw new InvalidDataException("只允许项目专用的同名测试图。");
            _paths.Add(key, Path.Combine(parent.FullName, key, "同名测试.dwg"));
        }
        Root = root;
        string? Grant(string name, string alias)
        {
            string grant = Path.Combine(labPath, name + ".local");
            if (!File.Exists(grant)) return null;
            NoLinks(root, grant);
            Rejection.Require(_paths.ContainsKey(alias) && File.ReadAllText(grant).Trim() == $"{pid}:{startTicks}:{alias}",
                "WRONG_FIXTURE", "测试范围与当前进程不符。");
            return _paths[alias];
        }
        IsolationPath = Grant("isolate", "E");
        SharedPath = Grant("shared", "E");
#if GCADAI_ERASE_TEST
        ErasePath = Grant("erase", "A");
#endif
#if GCADAI_LAB_IO
        CopyDestination = Grant("export", "G");
        if (CopyDestination != null) CopySource = _paths["D"];
#endif
        Check(First);
    }

    private string Root { get; }

    private static void NoLinks(string root, string path)
    {
        for (string? p = path; !string.Equals(p, root, StringComparison.OrdinalIgnoreCase); p = Path.GetDirectoryName(p))
            if (p == null || File.GetAttributes(p).HasFlag(FileAttributes.ReparsePoint))
                throw new Rejection("WRONG_FIXTURE", "测试路径不得经过重解析点。");
    }

    public void Check(string path)
    {
        Rejection.Require(_paths.ContainsValue(path), "WRONG_FIXTURE", "图纸不在当前进程的隔离清单中。");
        NoLinks(Root, path);
        if (!_digests.TryGetValue(path, out string? expected))
        {
            expected = Template;
            if (_paths.Any(p => p.Value == path && p.Key is "B" or "C" or "E" or "F" or "G"))
            {
                string manifest = path + ".sha256";
                NoLinks(Root, manifest);
                expected = File.ReadAllText(manifest).Trim();
            }
        }
        using var input = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        Rejection.Require(input.Length is > 0 and <= 4194304 && expected.Length == 64
            && Convert.ToHexString(SHA256.HashData(input)) == expected,
            "WRONG_FIXTURE", "测试图磁盘内容不符，已停止操作。");
        _digests.TryAdd(path, expected);
    }
}

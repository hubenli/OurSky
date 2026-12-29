using System.Diagnostics;
using System.IO;
using Microsoft.Win32;

namespace OurSky.Agent;

/// <summary>
/// 运行时可执行文件的位置解析：环境变量 → PATH → 注册表 → 常见安装目录。
/// 不把任何一台机器的绝对路径写死在默认值里；找不到时返回 null，由调用方给出可解释的错误。
/// </summary>
internal static class ToolLocator
{
    public const string PythonEnv = "OURSKY_AGENT_PYTHON";
    public const string NodeEnv = "OURSKY_AGENT_NODE";
    public const string EdgeEnv = "OURSKY_AGENT_EDGE";

    public static string? FindPython() => Find(PythonEnv, "python.exe", PythonCandidates());
    public static string? FindNode() => Find(NodeEnv, "node.exe", NodeCandidates());
    public static string? FindEdge() => Find(EdgeEnv, "msedge.exe", EdgeCandidates());

    private static string? Find(string envName, string exeName, IEnumerable<string> candidates)
    {
        var fromEnv = Environment.GetEnvironmentVariable(envName);
        if (!string.IsNullOrWhiteSpace(fromEnv) && File.Exists(fromEnv)) return Path.GetFullPath(fromEnv);
        foreach (var fromPath in FromPath(exeName)) return fromPath;
        foreach (var candidate in candidates)
            if (!string.IsNullOrWhiteSpace(candidate) && File.Exists(candidate)) return Path.GetFullPath(candidate);
        return null;
    }

    private static IEnumerable<string> FromPath(string exeName)
    {
        var path = Environment.GetEnvironmentVariable("PATH") ?? "";
        foreach (var dir in path.Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            string candidate;
            try { candidate = Path.Combine(dir, exeName); }
            catch (ArgumentException) { continue; }
            if (File.Exists(candidate)) yield return Path.GetFullPath(candidate);
        }
    }

    private static IEnumerable<string> PythonCandidates()
    {
        var local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        var programFiles = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);
        yield return @"C:\Python39\python.exe";
        yield return Path.Combine(programFiles, "Python313", "python.exe");
        yield return Path.Combine(programFiles, "Python312", "python.exe");
        yield return Path.Combine(local, "Programs", "Python", "Python313", "python.exe");
        yield return Path.Combine(local, "Programs", "Python", "Python312", "python.exe");
        foreach (var root in new[] { Path.Combine(local, "Programs", "Python"), programFiles })
        {
            if (!Directory.Exists(root)) continue;
            foreach (var version in Directory.EnumerateDirectories(root, "Python3*"))
            {
                var exe = Path.Combine(version, "python.exe");
                if (File.Exists(exe)) yield return exe;
            }
        }
        using var key = Registry.LocalMachine.OpenSubKey(@"SOFTWARE\Python\PythonCore");
        if (key is not null)
            foreach (var version in key.GetSubKeyNames())
            {
                var exe = key.OpenSubKey(version + @"\InstallPath")?.GetValue("ExecutablePath") as string;
                if (!string.IsNullOrWhiteSpace(exe)) yield return exe;
            }
    }

    private static IEnumerable<string> NodeCandidates()
    {
        var local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        var programFiles = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);
        var programFilesX86 = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86);
        yield return Path.Combine(programFiles, "nodejs", "node.exe");
        yield return Path.Combine(programFilesX86, "nodejs", "node.exe");
        yield return Path.Combine(local, "Programs", "nodejs", "node.exe");
        foreach (var (root, versionKey) in new[]
        {
            (Registry.LocalMachine, @"SOFTWARE\Node.js"),
            (Registry.CurrentUser, @"SOFTWARE\Node.js")
        })
        {
            using var key = root.OpenSubKey(versionKey);
            if (key?.GetValue("InstallPath") is string dir && !string.IsNullOrWhiteSpace(dir))
                yield return Path.Combine(dir, "node.exe");
        }
        // 部分桌面应用自带 node.exe，作为最后备选（例如 Adobe 的 libs 目录）。
        if (Directory.Exists(Path.Combine(programFiles, "Adobe")))
            foreach (var adobe in Directory.EnumerateDirectories(Path.Combine(programFiles, "Adobe")))
            {
                var bundled = Path.Combine(adobe, "libs", "node.exe");
                if (File.Exists(bundled)) yield return bundled;
            }
    }

    private static IEnumerable<string> EdgeCandidates()
    {
        var local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        var programFiles = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);
        var programFilesX86 = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86);
        yield return Path.Combine(programFilesX86, "Microsoft", "Edge", "Application", "msedge.exe");
        yield return Path.Combine(programFiles, "Microsoft", "Edge", "Application", "msedge.exe");
        yield return Path.Combine(local, "Microsoft", "Edge", "Application", "msedge.exe");
        foreach (var root in new[] { Registry.LocalMachine, Registry.CurrentUser })
        {
            using var key = root.OpenSubKey(@"SOFTWARE\Microsoft\Windows\CurrentVersion\App Paths\msedge.exe");
            if (key?.GetValue(null) is string path && !string.IsNullOrWhiteSpace(path))
                yield return path.Trim('"');
        }
    }
}

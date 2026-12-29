using System.IO;
using System.Runtime.InteropServices;
using Microsoft.Win32;

namespace OurSky.Automation.Execution;

internal static class InstalledApps
{
    private sealed record Entry(string Name, string[] Executables, params string[] Aliases);

    private static readonly Entry[] Apps =
    [
        new("QQ", ["QQ.exe"], "腾讯QQ", "腾讯 QQ", "QQNT", "企鹅"),
        new("微信", ["Weixin.exe", "WeChat.exe"], "微信电脑版", "WeChat", "Weixin"),
        new("Google Chrome", ["chrome.exe"], "Chrome", "Chrome浏览器", "Google Chrome 浏览器", "谷歌", "谷歌浏览器", "谷歌Chrome"),
        new("Microsoft Edge", ["msedge.exe"], "Edge", "Edge浏览器", "微软浏览器", "微软Edge"),
        new("Firefox", ["firefox.exe"], "火狐", "火狐浏览器", "Mozilla Firefox"),
        new("记事本", ["notepad.exe"], "Notepad", "Windows 记事本"),
        new("画图", ["mspaint.exe", "PaintApp.exe"], "画图软件", "画图板", "Microsoft Paint", "MS Paint", "Paint", "小画家", "mspaint"),
        new("文件资源管理器", ["explorer.exe"], "文件管理器", "资源管理器", "Windows 资源管理器", "Explorer", "File Explorer", "此电脑"),
        new("计算器", ["calc.exe", "CalculatorApp.exe"], "Calculator", "Calc"),
        new("Visual Studio Code", ["Code.exe"], "VS Code", "VSCode"),
        new("Word", ["WINWORD.EXE"], "Microsoft Word"),
        new("Excel", ["EXCEL.EXE"], "Microsoft Excel"),
        new("PowerPoint", ["POWERPNT.EXE"], "PPT", "Microsoft PowerPoint"),
        new("网易云音乐", ["cloudmusic.exe"], "网易云"),
        new("钉钉", ["DingTalk.exe"], "DingTalk"),
        new("飞书", ["Feishu.exe"], "Feishu")
    ];

    internal static string Normalize(string name)
    {
        name = name.Trim();
        if (name.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)) name = name[..^4];
        return CanonicalName(name) ?? Apps.FirstOrDefault(a =>
            a.Executables.Contains(name + ".exe", StringComparer.OrdinalIgnoreCase))?.Name ?? name;
    }

    internal static string[] Search(string query, CancellationToken token)
    {
        var matches = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var canonical = Normalize(query);
        if (IsProgramName(canonical) && Resolve(canonical, token) is { } file && File.Exists(file))
            matches.Add(canonical);
        var options = new EnumerationOptions { RecurseSubdirectories = true, IgnoreInaccessible = true,
            AttributesToSkip = FileAttributes.ReparsePoint };
        foreach (var folder in new[] { Environment.SpecialFolder.CommonPrograms, Environment.SpecialFolder.Programs })
        {
            var root = Environment.GetFolderPath(folder);
            if (!Directory.Exists(root)) continue;
            foreach (var link in Directory.EnumerateFiles(root, "*.lnk", options))
            {
                token.ThrowIfCancellationRequested();
                var label = Path.GetFileNameWithoutExtension(link);
                if (IsProgramName(label) && label.Contains(query, StringComparison.OrdinalIgnoreCase))
                    matches.Add(label);
                if (matches.Count >= 30) break;
            }
        }
        return matches.Take(30).ToArray();
    }

    public static string? CanonicalName(string name)
    {
        if (name is "浏览器" or "默认浏览器")
        {
            using var key = Registry.CurrentUser.OpenSubKey(
                @"Software\Microsoft\Windows\Shell\Associations\UrlAssociations\https\UserChoice");
            var id = key?.GetValue("ProgId") as string;
            if (id?.StartsWith("Chrome", StringComparison.OrdinalIgnoreCase) == true) return "Google Chrome";
            if (id?.StartsWith("Firefox", StringComparison.OrdinalIgnoreCase) == true) return "Firefox";
            if (id == "MSEdgeHTM" || name == "浏览器") return "Microsoft Edge";
            return null;
        }

        var compact = name.Replace(" ", "");
        return Apps.FirstOrDefault(app => app.Aliases.Append(app.Name).Any(alias =>
            string.Equals(compact, alias.Replace(" ", ""), StringComparison.OrdinalIgnoreCase)))?.Name;
    }

    public static bool Matches(string name, string executable) =>
        Apps.Any(app => app.Name == name && app.Executables.Contains(executable, StringComparer.OrdinalIgnoreCase))
        || IsProgramName(name) && string.Equals(name, Path.GetFileNameWithoutExtension(executable), StringComparison.OrdinalIgnoreCase);

    internal static bool IsProgramName(string name) => name.Length is > 0 and <= 100
        && name.IndexOfAny(Path.GetInvalidFileNameChars()) < 0 && !name.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)
        && !IsCommandHost(name);

    internal static bool IsCommandHost(string name) => name.ToLowerInvariant() is
        "cmd" or "powershell" or "pwsh" or "conhost" or "windowsterminal" or "wt" or "wscript" or "cscript"
        or "mshta" or "regedit" or "rundll32" or "python" or "node" or "oursky";

    public static string? Resolve(string name, CancellationToken token)
    {
        if (name == "当前窗口") return null;
        if (name == "文件资源管理器") return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "explorer.exe");
        if (name == "记事本") return Path.Combine(Environment.SystemDirectory, "notepad.exe");
        if (name == "计算器") return Path.Combine(Environment.SystemDirectory, "calc.exe");
        if (name == "画图")
        {
            // Windows 11 的新版画图通过每个用户的 App Execution Alias 启动；实际进程路径在 Microsoft.Paint 包内。
            var alias = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                @"Microsoft\WindowsApps\mspaint.exe");
            if (File.Exists(alias)) return alias;
            var legacy = Path.Combine(Environment.SystemDirectory, "mspaint.exe");
            if (File.Exists(legacy)) return legacy;
        }

        var app = Apps.FirstOrDefault(item => item.Name == name);
        if (app == null)
        {
            if (!IsProgramName(name)) return null;
            app = new Entry(name, [name + ".exe"]);
        }
        foreach (var root in new[] { Registry.LocalMachine, Registry.CurrentUser })
        foreach (var exe in app.Executables)
        {
            token.ThrowIfCancellationRequested();
            using var key = root.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\App Paths\" + exe);
            if (key?.GetValue(null) is string path && IsValid(name, path.Trim('"'))) return path.Trim('"');
        }

        var browserPath = name switch
        {
            "Google Chrome" => @"Google\Chrome\Application\chrome.exe",
            "Microsoft Edge" => @"Microsoft\Edge\Application\msedge.exe",
            "Firefox" => @"Mozilla Firefox\firefox.exe",
            _ => null
        };
        if (browserPath is not null)
        {
            foreach (var root in new[] { Environment.SpecialFolder.ProgramFiles, Environment.SpecialFolder.ProgramFilesX86, Environment.SpecialFolder.LocalApplicationData })
            {
                var path = Path.Combine(Environment.GetFolderPath(root), browserPath);
                if (IsValid(name, path)) return path;
            }
        }

        var options = new EnumerationOptions { RecurseSubdirectories = true, IgnoreInaccessible = true,
            AttributesToSkip = FileAttributes.ReparsePoint };
        foreach (var folder in new[] { Environment.SpecialFolder.CommonPrograms, Environment.SpecialFolder.Programs })
        {
            var root = Environment.GetFolderPath(folder);
            if (!Directory.Exists(root)) continue;
            foreach (var link in Directory.EnumerateFiles(root, "*.lnk", options))
            {
                token.ThrowIfCancellationRequested();
                var file = Path.GetFileNameWithoutExtension(link);
                if (!app.Aliases.Append(app.Name).Contains(file, StringComparer.OrdinalIgnoreCase)) continue;
                var target = ReadShortcut(link);
                if (target is not null && IsValid(name, target)) return target;
                if (target is not null && CanonicalName(name) == null && IsProgramName(name) &&
                    Path.IsPathFullyQualified(target) && !target.StartsWith(@"\\", StringComparison.Ordinal) &&
                    Path.GetExtension(target).Equals(".exe", StringComparison.OrdinalIgnoreCase) &&
                    !IsCommandHost(Path.GetFileNameWithoutExtension(target)) && File.Exists(target)) return target;
            }
        }
        return null;
    }

    public static bool IsValid(string name, string path) =>
        Path.IsPathFullyQualified(path) && !path.StartsWith(@"\\", StringComparison.Ordinal)
        && Matches(name, Path.GetFileName(path)) && File.Exists(path);

    // 只读取本机开始菜单中的目标程序，忽略快捷方式参数。
    private static string? ReadShortcut(string path)
    {
        var type = Type.GetTypeFromProgID("WScript.Shell");
        if (type is null) return null;
        object? shell = null;
        object? link = null;
        try
        {
            shell = Activator.CreateInstance(type);
            link = ((dynamic)shell!).CreateShortcut(path);
            return ((dynamic)link).TargetPath as string;
        }
        catch (COMException) { return null; }
        finally
        {
            if (link is not null) Marshal.ReleaseComObject(link);
            if (shell is not null) Marshal.ReleaseComObject(shell);
        }
    }
}

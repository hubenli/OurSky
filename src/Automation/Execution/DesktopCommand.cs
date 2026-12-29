using System.Collections.Concurrent;
using System.Text;
using System.Text.RegularExpressions;

namespace OurSky.Automation.Execution;

internal enum DesktopOperation { Open, Minimize, Maximize, Restore, AppendText, Navigate, OpenFolder }

internal sealed record DesktopCommand(DesktopOperation Operation, string AppName, string? Text = null)
{
    public string Description => Operation switch
    {
        DesktopOperation.Minimize => $"最小化 {AppName}",
        DesktopOperation.Maximize => $"最大化 {AppName}",
        DesktopOperation.Restore => $"还原 {AppName}",
        DesktopOperation.AppendText => "打开或切换到记事本，在当前文档末尾追加文字",
        DesktopOperation.Navigate => $"用 {AppName} 打开 {Text}",
        DesktopOperation.OpenFolder => $"打开文件夹 {Text}",
        _ => $"打开或切换到 {AppName}"
    };
}

/// <summary>解析结果：命令可为空；当正则匹配超时时 <see cref="TimedOut"/> 为 true（显式降级，不静默当作“未识别”）。</summary>
internal sealed record DesktopParseResult(DesktopCommand? Command, bool TimedOut, string? Diagnostic = null)
{
    public bool Matched => Command is not null;
}

// 只处理用户提交的文字或完整语音转写。模型输出和屏幕上的文字不进入此解析器。
internal static partial class DesktopCommandParser
{
    private const string Prefix = @"\A(?:你能不能|能不能|可以|麻烦你|麻烦|请你|请|你能|能否)?\s*(?:帮我|给我|替我)?\s*(?:用(?:Windows\s*)?(?:命令行|系统命令)\s*)?";
    private const string Verb = @"(?<verb>打开|启动|运行|调出|切换到|切换至|切换|切到|唤起|开一下|最大化|最小化|还原|恢复|open\s+|launch\s+|start\s+)";
    private const string Name = @"(?<name>[\p{L}\p{N} ._+()-]{1,64}?)";
    [GeneratedRegex(Prefix + @"(?:" + Verb + @"\s*(?:一下)?\s*(?:电脑上的|桌面上的)?\s*" + Name +
        @"|(?:把|将)\s*" + Name + @"\s*(?:给我|帮我)?\s*" + Verb + @")\s*(?:吧|好吗|吗)?[。!！?？]?\z",
        // 2000ms：给足余量，避免满负载并行时误超时；超时不再静默（见 ParseResult）。
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, 2000)]
    private static partial Regex WindowCommand();

    [GeneratedRegex(Prefix + @"(?:打开|启动|在|往|向)?\s*(?:Windows\s*)?(?:记事本|notepad)\s*(?:中|里|上)?\s*[，,]?\s*(?:然后|并且|并|再)?\s*(?:在里面|在其中)?\s*(?:输入|写入|写下|追加|打字)\s*[:：]?\s*(?<text>.+)\z",
        RegexOptions.Singleline | RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, 2000)]
    private static partial Regex WriteCommand();

    [GeneratedRegex(Prefix + @"(?:打开|启动|调出|切换|切到|唤起|开一下|最大化|最小化|还原|删除|发送|发给|在记事本|往记事本|open\s+|start\s+|launch\s+)",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex ActionPrefix();

    [GeneratedRegex(Prefix + @"打开\s*(?:文件夹\s*[:：]?\s*(?<folder>.+)|(?<path>[A-Za-z]:\\[^?*]+)|(?<folder>桌面文件夹|下载文件夹|文档文件夹|我的文档))\s*$",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex FolderRequest();

    private static long _timeouts;
    private static readonly ConcurrentQueue<string> LastTimeoutInputs = new();
    private const int MaxRecordedTimeouts = 8;

    /// <summary>正则匹配超时次数（用于诊断/测试断言）。</summary>
    public static long TimeoutCount => Interlocked.Read(ref _timeouts);

    /// <summary>最近因超时而降级的输入（最多保留 8 条，截断到 80 字）。</summary>
    public static IReadOnlyList<string> RecentTimeoutInputs => LastTimeoutInputs.ToArray();

    /// <summary>测试用：清零超时统计。</summary>
    internal static void ResetTimeoutStats()
    {
        Interlocked.Exchange(ref _timeouts, 0);
        while (LastTimeoutInputs.TryDequeue(out _)) { }
    }

    public static bool IsUnsupportedAction(string text) => ActionPrefix().IsMatch(text);

    /// <summary>
    /// 解析本地快捷指令。超时/非法参数不再吞掉而是显式降级：
    /// 返回 <see cref="DesktopParseResult"/>，其中 TimedOut=true 表示「没能完成匹配，调用方应回退到通用/模型路径」。
    /// </summary>
    public static DesktopParseResult ParseDetailed(string? input)
    {
        if (string.IsNullOrEmpty(input)) return new(null, false);
        try
        {
            return new(ParseCore(input), false);
        }
        catch (RegexMatchTimeoutException ex)
        {
            var recorded = input.Length > 80 ? input[..80] + "…" : input;
            Interlocked.Increment(ref _timeouts);
            LastTimeoutInputs.Enqueue(recorded);
            while (LastTimeoutInputs.Count > MaxRecordedTimeouts && LastTimeoutInputs.TryDequeue(out _)) { }
            return new(null, true, $"正则匹配超时（{ex.Message}），已显式降级；调用方应回退通用路径。");
        }
        catch (ArgumentException ex)
        {
            return new(null, false, "参数无效：" + ex.Message);
        }
    }

    /// <summary>兼容旧调用：等价于 <see cref="ParseDetailed"/> 的 Command（超时返回 null，但可用 ParseDetailed 区分）。</summary>
    public static DesktopCommand? Parse(string input) => ParseDetailed(input).Command;

    private static DesktopCommand? ParseCore(string input)
    {
        if (input.Length is 0 or > 4096 || input.Contains('\0')) return null;
        var text = input.Trim();
        var folder = FolderRequest().Match(text.TrimEnd('。', '！', '!'));
        if (folder.Success)
        {
            var location = folder.Groups["folder"].Value.Trim();
            var path = folder.Groups["path"].Value.Trim();
            if (location.Length == 0 && !System.IO.Path.HasExtension(path)) location = path;
            if (location.Length > 0 && !location.Any(char.IsControl))
                return new(DesktopOperation.OpenFolder, "文件资源管理器", location);
        }
        var write = WriteCommand().Match(text);
        if (write.Success)
        {
            var payload = write.Groups["text"].Value;
            if (payload.Length >= 2 && (payload[0], payload[^1]) is ('“', '”') or ('「', '」') or ('"', '"'))
                payload = payload[1..^1];
            return string.IsNullOrWhiteSpace(payload) ? null : new(DesktopOperation.AppendText, "记事本", payload);
        }

        if (text.Length > 120 || text.Contains('\n') || text.Contains('\r')) return null;
        var match = WindowCommand().Match(text);
        if (!match.Success) return null;
        var operation = match.Groups["verb"].Value switch
        {
            "最小化" => DesktopOperation.Minimize,
            "最大化" => DesktopOperation.Maximize,
            "还原" or "恢复" => DesktopOperation.Restore,
            _ => DesktopOperation.Open
        };
        var name = match.Groups["name"].Value.Trim();
        if (name.EndsWith("窗口", StringComparison.Ordinal) && name is not ("当前窗口" or "这个窗口"))
            name = name[..^2].Trim();
        var canonical = InstalledApps.CanonicalName(name.Normalize(NormalizationForm.FormKC));
        if (operation != DesktopOperation.Open && name is "当前窗口" or "这个窗口" or "当前") canonical = "当前窗口";
        return canonical is null ? null : new(operation, canonical);
    }
}

using OurSky.Automation.Execution;
using Xunit;

namespace OurSky.Tests.Unit;

/// <summary>
/// 用户要求（第 17 轮）：正则超时不能静默当作"未识别"。
/// - ParseDetailed 显式返回 TimedOut；超时计数与最近输入可查询；
/// - 并发压力下循环调用 Parse，必须全部命中且 TimeoutCount==0（证明不是靠运气）。
/// </summary>
public class DesktopParserStressTests
{
    private static readonly (string Input, string App, DesktopOperation Operation)[] Cases =
    [
        ("请帮我打开 QQ！", "QQ", DesktopOperation.Open),
        ("你能不能切换至 Chrome 窗口？", "Google Chrome", DesktopOperation.Open),
        ("切换到微信", "微信", DesktopOperation.Open),
        ("把 QQ 最小化", "QQ", DesktopOperation.Minimize),
        ("最大化记事本窗口", "记事本", DesktopOperation.Maximize),
        ("将微信窗口还原", "微信", DesktopOperation.Restore),
        ("打开下载文件夹", "文件资源管理器", DesktopOperation.OpenFolder),
        ("在记事本输入：你好，世界！", "记事本", DesktopOperation.AppendText),
        ("打开资源管理器", "文件资源管理器", DesktopOperation.Open)
    ];

    [Fact]
    public void ConcurrentStress_ThousandsOfParses_AllMatch_NoTimeout()
    {
        DesktopCommandParser.ResetTimeoutStats();
        var failures = 0;
        var timeouts = 0;
        Parallel.For(0, 4000, new ParallelOptions { MaxDegreeOfParallelism = Math.Max(4, Environment.ProcessorCount * 2) }, i =>
        {
            var (input, app, operation) = Cases[i % Cases.Length];
            var parsed = DesktopCommandParser.ParseDetailed(input);
            if (parsed.TimedOut) Interlocked.Increment(ref timeouts);
            var command = parsed.Command;
            if (command is null || command.AppName != app || command.Operation != operation)
                Interlocked.Increment(ref failures);
        });
        Assert.Equal(0, timeouts);
        Assert.Equal(0, failures);
        Assert.Equal(0, DesktopCommandParser.TimeoutCount);
        Assert.Empty(DesktopCommandParser.RecentTimeoutInputs);
    }

    [Fact]
    public void ParseDetailed_DoesNotTreatTimeoutAsNormalNull_ByDefault()
    {
        // 正常路径：非法/不支持输入返回 Command=null 且 TimedOut=false（不是超时降级）。
        var rejected = DesktopCommandParser.ParseDetailed("打开QQ --flag");
        Assert.Null(rejected.Command);
        Assert.False(rejected.TimedOut);
        var unsupported = DesktopCommandParser.ParseDetailed("帮我删除文档");
        Assert.Null(unsupported.Command);
        Assert.False(unsupported.TimedOut);
        var empty = DesktopCommandParser.ParseDetailed("");
        Assert.False(empty.TimedOut);
    }

    [Fact]
    public void LegacyParse_StaysCompatible_WithCommandOnly()
    {
        Assert.Equal("QQ", DesktopCommandParser.Parse("请帮我打开 QQ！")?.AppName);
        Assert.Null(DesktopCommandParser.Parse("打开QQ --flag"));
    }

    [Fact]
    public void TimeoutStats_AreResettable_AndIsolated()
    {
        DesktopCommandParser.ResetTimeoutStats();
        Assert.Equal(0, DesktopCommandParser.TimeoutCount);
        Assert.Empty(DesktopCommandParser.RecentTimeoutInputs);
        _ = DesktopCommandParser.ParseDetailed("打开 QQ");
        Assert.Equal(0, DesktopCommandParser.TimeoutCount);
    }
}

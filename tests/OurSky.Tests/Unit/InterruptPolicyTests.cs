using OurSky.Agent;
using Xunit;

namespace OurSky.Tests.Unit;

/// <summary>S2-B：打断细化（打断播报 / 改口 / 停止 / 新任务四类，互不误伤）。</summary>
public class InterruptPolicyTests
{
    [Theory]
    [InlineData("", "None")]
    [InlineData("   ", "None")]
    [InlineData("停止", "Stop")]
    [InlineData("停止。", "Stop")]
    [InlineData("停止执行", "Stop")]
    [InlineData("取消任务", "Stop")]
    [InlineData("关闭麦克风", "Stop")]
    [InlineData("算了", "Stop")]
    [InlineData("停一下", "Stop")]
    [InlineData("等一下", "BargeIn")]
    [InlineData("等等", "BargeIn")]
    [InlineData("别说了。", "BargeIn")]
    [InlineData("静音", "BargeIn")]
    [InlineData("改成红色", "Revision")]
    [InlineData("加上标题", "Revision")]
    [InlineData("不要用脚本", "Revision")]
    [InlineData("打开记事本", "NewTask")]
    [InlineData("今天天气怎么样", "NewTask")]
    public void Classify_DistinguishesFourKinds(string text, string expected)
        => Assert.Equal(expected, AgentInterruptPolicy.Classify(text).ToString());

    [Fact]
    public void Stop_TakesPrecedence_OverBargeInAndRevision()
    {
        // 「停一下」既是打断语也在旧 StopPhrases 里：Stop 优先，保证能停任务/会话。
        Assert.Equal(InterruptKind.Stop, AgentInterruptPolicy.Classify("停一下"));
        Assert.True(AgentInterruptPolicy.IsStop("停一下"));
        Assert.False(AgentInterruptPolicy.IsBargeInOnly("停一下"));
    }

    [Fact]
    public void BargeIn_DoesNotStopTask_AndDoesNotTriggerRevisionOrNewTask()
    {
        var barge = AgentInterruptPolicy.Classify("等一下");
        Assert.Equal(InterruptKind.BargeIn, barge);
        Assert.False(AgentRevisionPolicy.IsRevision("等一下"));
        Assert.False(AgentInterruptPolicy.IsStop("等一下"));
    }

    [Fact]
    public void NullAndEmpty_AreNone_AndNotStop()
    {
        Assert.Equal(InterruptKind.None, AgentInterruptPolicy.Classify(null));
        Assert.Equal(InterruptKind.None, AgentInterruptPolicy.Classify(""));
        Assert.False(AgentInterruptPolicy.IsStop(null));
        Assert.False(AgentInterruptPolicy.IsBargeInOnly(null));
    }

    [Fact]
    public void RevisionWhenTaskRunning_StaysRevisionKind()
    {
        // 与旧路径一致：只判定文本类别；「是否在跑任务」由调用方决定。
        Assert.Equal(InterruptKind.Revision, AgentInterruptPolicy.Classify("颜色调成蓝色"));
        Assert.Equal(InterruptKind.NewTask, AgentInterruptPolicy.Classify("帮我打开计算器"));
    }
}

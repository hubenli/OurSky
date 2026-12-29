using OurSky.Agent;
using OurSky.Desktop;
using Xunit;

namespace OurSky.Tests.Unit;

/// <summary>边听边做：语音意图路由与策略（纯函数，无网络/无 UI）。</summary>
public class VoiceIntentRouterTests
{
    [Theory]
    [InlineData(null, "Unclear")]
    [InlineData("   ", "Unclear")]
    [InlineData("。", "Unclear")]
    [InlineData("嗯", "Unclear")]
    [InlineData("嗯嗯", "Unclear")]
    public void Classify_EmptyOrFiller_IsUnclear(string? text, string expected)
        => Assert.Equal(Enum.Parse<VoiceIntentKind>(expected), VoiceIntentRouter.Classify(text));

    [Theory]
    [InlineData("停止")]
    [InlineData("停止执行")]
    [InlineData("取消任务")]
    [InlineData("别做了")]
    [InlineData("请停止")]
    [InlineData("停止吧")]
    [InlineData("快停下")]
    [InlineData("暂停")]
    public void Classify_StopPhrase_IsStop(string text)
        => Assert.Equal(VoiceIntentKind.Stop, VoiceIntentRouter.Classify(text));

    [Theory]
    [InlineData("等一下")]
    [InlineData("别说了")]
    [InlineData("静音")]
    [InlineData("先等一下")]
    [InlineData("暂停播放")]
    public void Classify_BargeInOnly_IsBargeInOnly(string text)
        => Assert.Equal(VoiceIntentKind.BargeInOnly, VoiceIntentRouter.Classify(text));

    [Theory]
    [InlineData("清除标注")]
    [InlineData("把字幕调大")]
    [InlineData("看上面那个屏幕")]
    public void Classify_CompanionCommand_IsCompanion(string text)
        => Assert.Equal(VoiceIntentKind.Companion, VoiceIntentRouter.Classify(text));

    [Theory]
    [InlineData("改成红色")]
    [InlineData("把颜色换成蓝色")]
    [InlineData("不要用脚本")]
    public void Classify_Revision_IsRevision(string text)
        => Assert.Equal(VoiceIntentKind.Revision, VoiceIntentRouter.Classify(text));

    [Fact]
    public void Classify_Question_IsQuestion()
        => Assert.Equal(VoiceIntentKind.Question, VoiceIntentRouter.Classify("为什么不动了"));

    [Theory]
    [InlineData("怎么打开记事本")]
    [InlineData("现在几点了")]
    [InlineData("今天天气怎么样")]
    public void Classify_InterrogativeWithoutRequestMarker_IsQuestion(string text)
        => Assert.Equal(VoiceIntentKind.Question, VoiceIntentRouter.Classify(text));

    [Theory]
    [InlineData("能不能帮我打开微信？")]
    [InlineData("可以帮我截图吗")]
    [InlineData("能不能打开微信")]
    public void Classify_PoliteRequest_IsRequestNotQuestion(string text)
        => Assert.Equal(VoiceIntentKind.NewTask, VoiceIntentRouter.Classify(text));

    [Theory]
    [InlineData("打开威信")]
    [InlineData("嗯，打开记事本")]
    [InlineData("打开我的记事薄")]
    [InlineData("最大贯穿口")]
    public void Classify_MisrecognizedOrFillerPrefixedCommand_IsStillNewTask(string text)
        => Assert.Equal(VoiceIntentKind.NewTask, VoiceIntentRouter.Classify(text));

    [Theory]
    [InlineData("好的")]
    [InlineData("你好")]
    [InlineData("嗯嗯")]
    public void Classify_AckOrGreeting_IsUnclear(string text)
        => Assert.Equal(VoiceIntentKind.Unclear, VoiceIntentRouter.Classify(text));

    [Theory]
    [InlineData("那个东西")]
    [InlineData("东西")]
    [InlineData("可能吧")]
    public void Classify_TextWithoutActionSignal_IsAmbiguous(string text)
        => Assert.Equal(VoiceIntentKind.Ambiguous, VoiceIntentRouter.Classify(text));

    [Fact]
    public void ClassifyDecision_ExposesNormalizedText()
    {
        var decision = VoiceIntentRouter.ClassifyDecision("嗯，打开威信");
        Assert.Equal("打开微信", decision.Text);
        Assert.Equal(VoiceIntentKind.NewTask, decision.Kind);
        Assert.True(decision.Confidence > 0.5);
    }

    [Theory]
    [InlineData("停止", true, "Stop")]
    [InlineData("请停止", true, "Stop")]
    [InlineData("等一下", true, "BargeInOnly")]
    [InlineData("停止后打开微信", false, "")]
    [InlineData("打开微信", false, "")]
    public void TryClassifyQuick_OnlyExactShortCommands(string text, bool expected, string expectedKind)
    {
        var actual = VoiceIntentRouter.TryClassifyQuick(text, out var kind);
        Assert.Equal(expected, actual);
        if (expected) Assert.Equal(Enum.Parse<VoiceIntentKind>(expectedKind), kind);
    }

    [Theory]
    [InlineData("打开记事本")]
    [InlineData("不要打开记事本，打开计算器")]
    public void Classify_OrdinarySentence_IsNewTask(string text)
        => Assert.Equal(VoiceIntentKind.NewTask, VoiceIntentRouter.Classify(text));

    [Fact]
    public void Classify_StopHasPriorityOverRevision()
        => Assert.Equal(VoiceIntentKind.Stop, VoiceIntentRouter.Classify("停止"));

    [Theory]
    [InlineData("Stop", true, "CancelTask")]
    [InlineData("Stop", false, "CancelTask")]
    [InlineData("BargeInOnly", true, "StopPlayback")]
    [InlineData("Companion", true, "Companion")]
    [InlineData("Revision", true, "Steer")]
    [InlineData("Revision", false, "NewTask")]
    [InlineData("Unclear", true, "KeepTask")]
    [InlineData("Unclear", false, "Ignore")]
    [InlineData("Question", true, "SteerQuestion")]
    [InlineData("Question", false, "NewTask")]
    [InlineData("Ambiguous", true, "KeepTask")]
    [InlineData("Ambiguous", false, "NewTask")]
    [InlineData("NewTask", true, "NewTask")]
    public void Policy_MapsIntentAndTaskState_ToAction(string kind, bool taskRunning, string expected)
        => Assert.Equal(Enum.Parse<VoiceTaskAction>(expected),
            VoiceTaskPolicy.Decide(Enum.Parse<VoiceIntentKind>(kind), taskRunning));

    [Fact]
    public void Unclear_WhileRunning_DoesNotCancelTask()
    {
        var action = VoiceTaskPolicy.Decide(VoiceIntentRouter.Classify("嗯"), taskRunning: true);
        Assert.NotEqual(VoiceTaskAction.CancelTask, action);
        Assert.NotEqual(VoiceTaskAction.NewTask, action);
    }

    [Fact]
    public void Question_WhileRunning_DoesNotCancelTask()
    {
        var action = VoiceTaskPolicy.Decide(VoiceIntentRouter.Classify("为什么不动了"), taskRunning: true);
        Assert.Equal(VoiceTaskAction.SteerQuestion, action);
    }

    [Fact]
    public void Ambiguous_WhileRunning_DoesNotCancelTask()
    {
        var action = VoiceTaskPolicy.Decide(VoiceIntentRouter.Classify("那个东西"), taskRunning: true);
        Assert.Equal(VoiceTaskAction.KeepTask, action);
    }
}

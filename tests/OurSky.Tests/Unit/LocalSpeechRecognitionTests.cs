using OurSky.Speech;
using Xunit;

namespace OurSky.Tests.Unit;

/// <summary>2026-12-30：本地 SAPI 低置信度命令放行与领域纠错（纯函数，不启动识别器）。</summary>
public sealed class LocalSpeechRecognitionTests
{
    [Theory]
    [InlineData("打开的清单", 0.0632f, "打开记事本")]
    [InlineData("打开威信", 0.3597f, "打开微信")]
    [InlineData("打开浏览器", 0.1395f, "打开浏览器")]
    [InlineData("最大贯穿口", 0.0951f, "最大化窗口")]
    [InlineData("当我打开听罢由", 0.0844f, "帮我打开QQ")]
    [InlineData("听切", 0.015f, "停止")]
    [InlineData("当以下", 0.2415f, "等一下")]
    [InlineData("把字幕条大", 0.1301f, "把字幕调大")]
    [InlineData("今后享有现在", 0.0598f, "屏幕上有什么")]
    [InlineData("在近代修筑你好", 0.1035f, "在记事本输入你好")]
    public void Evaluate_NormalizesAndAcceptsKnownCommands(string raw, float confidence, string expected)
    {
        var detail = WindowsVoice.Evaluate(raw, confidence);
        Assert.True(detail.Accepted);
        Assert.Equal(expected, detail.Text);
        Assert.Equal(raw, detail.RawText);
        Assert.Equal(confidence, detail.RawConfidence);
        Assert.False(detail.BelowThreshold);
        Assert.False(detail.NoSpeech);
    }

    [Fact]
    public void Evaluate_LowConfidenceFreeText_IsStillRejected()
    {
        var detail = WindowsVoice.Evaluate("今天天气不错", 0.08f);
        Assert.False(detail.Accepted);
        Assert.Equal("", detail.Text);
        Assert.Equal("今天天气不错", detail.RawText);
        Assert.True(detail.BelowThreshold);
    }

    [Fact]
    public void Evaluate_CommandBelowFloor_IsRejected()
    {
        var detail = WindowsVoice.Evaluate("听切", 0.009f);
        Assert.False(detail.Accepted);
        Assert.True(detail.BelowThreshold);
    }

    [Fact]
    public void Evaluate_EmptyOrFiller_IsNotAccepted()
    {
        Assert.True(WindowsVoice.Evaluate("", 0f).NoSpeech);
        var filler = WindowsVoice.Evaluate("嗯嗯", 0.3f);
        Assert.False(filler.Accepted);
        Assert.True(filler.BelowThreshold);
        Assert.False(filler.NoSpeech);
    }
}

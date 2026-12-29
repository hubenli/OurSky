using OurSky.Speech;
using Xunit;

namespace OurSky.Tests.Unit;

/// <summary>第 43 轮：语音转写后处理（同音纠错、去句首口气词、幂等、不误伤正常文本）。</summary>
public class TranscriptNormalizerTests
{
    [Theory]
    [InlineData("打开威信", "打开微信")]
    [InlineData("打开记事薄", "打开记事本")]
    [InlineData("最大贯穿口", "最大化窗口")]
    [InlineData("打开的清单", "打开记事本")]
    [InlineData("当我打开听罢由", "帮我打开QQ")]
    [InlineData("当我打开的信贷", "帮我打开记事本")]
    [InlineData("把字幕条大", "把字幕调大")]
    [InlineData("今后享有现在", "屏幕上有什么")]
    [InlineData("在近代修筑你好", "在记事本输入你好")]
    [InlineData("听切", "停止")]
    [InlineData("当以下", "等一下")]
    [InlineData("嗯打开记事本", "打开记事本")]
    [InlineData("呃，那个打开微信", "打开微信")]
    [InlineData("今天 切还 到 微信", "今天 切换 到 微信")]
    public void Normalize_FixesCommonMisrecognitions_AndLeadingFillers(string raw, string expected)
        => Assert.Equal(expected, TranscriptNormalizer.Normalize(raw).Text);

    [Theory]
    [InlineData("打开微信")]
    [InlineData("请把浏览器最大化")]
    [InlineData("不要打开记事本，打开计算器")]
    public void Normalize_LeavesCleanCommandUntouched(string text)
    {
        var result = TranscriptNormalizer.Normalize(text);
        Assert.Equal(text, result.Text);
        Assert.False(result.Changed);
    }

    [Fact]
    public void Normalize_IsIdempotent_AndRecordsAppliedRules()
    {
        var once = TranscriptNormalizer.Normalize("嗯，打开威信");
        Assert.Equal("打开微信", once.Text);
        Assert.NotEmpty(once.Applied);
        var twice = TranscriptNormalizer.Normalize(once.Text);
        Assert.Equal(once.Text, twice.Text);
        Assert.False(twice.Changed);
    }

    [Fact]
    public void Normalize_EmptyOrFiller_DoesNotInventText()
    {
        Assert.Equal("", TranscriptNormalizer.Normalize("   ").Text);
        Assert.Equal("嗯", TranscriptNormalizer.Normalize("嗯").Text);
        Assert.True(TranscriptNormalizer.IsOnlyFiller("嗯嗯"));
        Assert.False(TranscriptNormalizer.IsOnlyFiller("打开微信"));
    }

    [Fact]
    public void AsrPrompt_ComesFromSameDomainLexicon()
    {
        var prompt = TranscriptNormalizer.DefaultAsrPrompt;
        Assert.Contains("打开", prompt);
        Assert.Contains("记事本", prompt);
        Assert.Contains("微信", prompt);
    }
}

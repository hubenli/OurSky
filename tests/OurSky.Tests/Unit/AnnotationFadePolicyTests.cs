using OurSky.Annotations;
using Xunit;

namespace OurSky.Tests.Unit;

/// <summary>U-1：标注淡出策略（默认关闭；OURSKY_ANNOTATION_FADE_MS 启用）。</summary>
[Collection("EnvironmentVariables")]
public class AnnotationFadePolicyTests
{
    [Theory]
    [InlineData(null, 0)]
    [InlineData("", 0)]
    [InlineData("abc", 0)]
    [InlineData("0", 0)]
    [InlineData("50", 0)]
    [InlineData("-100", 0)]
    [InlineData("100", 100)]
    [InlineData("3000", 3000)]
    [InlineData("999999", AnnotationFadePolicy.MaxFadeMs)]
    public void Parse_ReturnsExpectedFadeMs(string? raw, int expected)
        => Assert.Equal(expected, AnnotationFadePolicy.Parse(raw));

    [Fact]
    public void EnvironmentVariable_EnablesOrDisablesFade()
    {
        var prev = Environment.GetEnvironmentVariable(AnnotationFadePolicy.Env);
        try
        {
            Environment.SetEnvironmentVariable(AnnotationFadePolicy.Env, null);
            Assert.Equal(0, AnnotationFadePolicy.FadeMs);
            Assert.False(AnnotationFadePolicy.Enabled);

            Environment.SetEnvironmentVariable(AnnotationFadePolicy.Env, "2500");
            Assert.Equal(2500, AnnotationFadePolicy.FadeMs);
            Assert.True(AnnotationFadePolicy.Enabled);
        }
        finally { Environment.SetEnvironmentVariable(AnnotationFadePolicy.Env, prev); }
    }
}

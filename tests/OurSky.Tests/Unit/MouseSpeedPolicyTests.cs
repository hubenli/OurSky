using OurSky.Automation.Execution;
using Xunit;

namespace OurSky.Tests.Unit;

/// <summary>鼠标速度档位（对照 Skydive 的鼠标速度设置）：默认 Normal = 现状；slow ×1.6、fast ÷2。</summary>
[Collection("EnvironmentVariables")]
public class MouseSpeedPolicyTests
{
    [Theory]
    [InlineData(null, "Normal")]
    [InlineData("", "Normal")]
    [InlineData("normal", "Normal")]
    [InlineData("unknown", "Normal")]
    [InlineData("slow", "Slow")]
    [InlineData("SLOW", "Slow")]
    [InlineData("fast", "Fast")]
    [InlineData("Fast", "Fast")]
    public void Parse_MapsValues_AndDefaultsToNormal(string? raw, string expected)
        => Assert.Equal(Enum.Parse<MouseSpeed>(expected), MouseSpeedPolicy.Parse(raw));

    [Fact]
    public void Scale_NormalIsUnchanged_SlowSlower_FastFaster()
    {
        Assert.Equal(100, MouseSpeedPolicy.Scale(100, MouseSpeed.Normal));
        Assert.Equal(160, MouseSpeedPolicy.Scale(100, MouseSpeed.Slow));
        Assert.Equal(50, MouseSpeedPolicy.Scale(100, MouseSpeed.Fast));
        Assert.True(MouseSpeedPolicy.Scale(1, MouseSpeed.Fast) >= 1);
    }

    [Theory]
    [InlineData(0, 0, false, 1)]
    [InlineData(5, 3, false, 1)]
    [InlineData(14, 0, false, 1)]
    [InlineData(15, 0, false, 2)]
    [InlineData(5000, 0, false, 160)]
    [InlineData(5, 3, true, 20)]
    public void DenseHandDrawingPoints_DoNotForceExtraInterpolationSteps(int dx, int dy, bool slow, int expected)
        => Assert.Equal(expected, MouseInjector.InterpolationSteps(dx, dy, slow));

    [Fact]
    public void EnvironmentVariable_OverridesSpeed()
    {
        var prev = Environment.GetEnvironmentVariable(MouseSpeedPolicy.Env);
        try
        {
            Environment.SetEnvironmentVariable(MouseSpeedPolicy.Env, null);
            Assert.Equal(MouseSpeed.Normal, MouseSpeedPolicy.Speed);
            Environment.SetEnvironmentVariable(MouseSpeedPolicy.Env, "fast");
            Assert.Equal(MouseSpeed.Fast, MouseSpeedPolicy.Speed);
        }
        finally { Environment.SetEnvironmentVariable(MouseSpeedPolicy.Env, prev); }
    }
}

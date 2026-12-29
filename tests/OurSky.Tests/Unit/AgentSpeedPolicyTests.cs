using OurSky.Agent;
using Xunit;

namespace OurSky.Tests.Unit;

/// <summary>C-1：动作速度档位与模型速度（纯函数 + 环境变量解析；默认行为不变）。</summary>
[Collection("EnvironmentVariables")]
public class AgentSpeedPolicyTests
{
    [Theory]
    [InlineData(null, "Balanced")]
    [InlineData("", "Balanced")]
    [InlineData("balanced", "Balanced")]
    [InlineData("BALANCED", "Balanced")]
    [InlineData("unknown", "Balanced")]
    public void ParseAction_DefaultAndUnknown_AreBalanced(string? raw, string expected)
        => Assert.Equal(Enum.Parse<AgentActionSpeed>(expected), AgentSpeedPolicy.ParseAction(raw));

    [Theory]
    [InlineData("deliberate")]
    [InlineData("DELIBERATE")]
    [InlineData("slow")]
    public void ParseAction_Deliberate_Variants(string raw)
        => Assert.Equal(AgentActionSpeed.Deliberate, AgentSpeedPolicy.ParseAction(raw));

    [Fact]
    public void ParseAction_Fast() => Assert.Equal(AgentActionSpeed.Fast, AgentSpeedPolicy.ParseAction("fast"));

    [Theory]
    [InlineData(null, "Default")]
    [InlineData("", "Default")]
    [InlineData("default", "Default")]
    [InlineData("unknown", "Default")]
    public void ParseModel_DefaultAndUnknown_AreDefault(string? raw, string expected)
        => Assert.Equal(Enum.Parse<AgentModelSpeed>(expected), AgentSpeedPolicy.ParseModel(raw));

    [Theory]
    [InlineData("fastest")]
    [InlineData("FASTEST")]
    [InlineData("fast")]
    public void ParseModel_Fastest_Variants(string raw)
        => Assert.Equal(AgentModelSpeed.Fastest, AgentSpeedPolicy.ParseModel(raw));

    [Fact]
    public void SettleAndSequential_OnlyDeliberateDiffers()
    {
        Assert.True(AgentSpeedPolicy.SettleMs(AgentActionSpeed.Deliberate) > 0);
        Assert.Equal(0, AgentSpeedPolicy.SettleMs(AgentActionSpeed.Balanced));
        Assert.Equal(0, AgentSpeedPolicy.SettleMs(AgentActionSpeed.Fast));

        Assert.True(AgentSpeedPolicy.ForceSequential(AgentActionSpeed.Deliberate));
        Assert.False(AgentSpeedPolicy.ForceSequential(AgentActionSpeed.Balanced));
        Assert.False(AgentSpeedPolicy.ForceSequential(AgentActionSpeed.Fast));
    }

    [Fact]
    public void RetryDelays_ScaleBySpeed_AndBalancedIsUnchanged()
    {
        Assert.Equal(150, AgentSpeedPolicy.ScaleRetryDelay(150, AgentActionSpeed.Balanced));
        Assert.Equal(300, AgentSpeedPolicy.ScaleRetryDelay(150, AgentActionSpeed.Deliberate));
        Assert.Equal(150, AgentSpeedPolicy.ScaleRetryDelay(300, AgentActionSpeed.Fast));
        Assert.True(AgentSpeedPolicy.ScaleRetryDelay(1, AgentActionSpeed.Fast) >= 1);
    }

    [Fact]
    public void FocusRetry_BalancedMatchesOriginalConstants()
    {
        Assert.Equal(120, AgentSpeedPolicy.FocusRetryDelayMs(AgentActionSpeed.Balanced));
        Assert.Equal(8, AgentSpeedPolicy.FocusRetryAttempts(AgentActionSpeed.Balanced));
        Assert.True(AgentSpeedPolicy.FocusRetryDelayMs(AgentActionSpeed.Deliberate) > 120);
        Assert.True(AgentSpeedPolicy.FocusRetryDelayMs(AgentActionSpeed.Fast) < 120);
        Assert.True(AgentSpeedPolicy.FocusRetryAttempts(AgentActionSpeed.Deliberate) > 8);
        Assert.True(AgentSpeedPolicy.FocusRetryAttempts(AgentActionSpeed.Fast) < 8);
    }

    [Fact]
    public void EffectiveThinking_FastestForcesOff_DefaultKeepsConfigured()
    {
        Assert.True(AgentSpeedPolicy.EffectiveThinking(true, AgentModelSpeed.Default));
        Assert.False(AgentSpeedPolicy.EffectiveThinking(false, AgentModelSpeed.Default));
        Assert.False(AgentSpeedPolicy.EffectiveThinking(true, AgentModelSpeed.Fastest));
        Assert.False(AgentSpeedPolicy.EffectiveThinking(false, AgentModelSpeed.Fastest));
    }

    [Fact]
    public void EnvironmentVariables_Override_AndUnsetRestoreDefaults()
    {
        var prevAction = Environment.GetEnvironmentVariable(AgentSpeedPolicy.ActionSpeedEnv);
        var prevModel = Environment.GetEnvironmentVariable(AgentSpeedPolicy.ModelSpeedEnv);
        try
        {
            Environment.SetEnvironmentVariable(AgentSpeedPolicy.ActionSpeedEnv, null);
            Environment.SetEnvironmentVariable(AgentSpeedPolicy.ModelSpeedEnv, null);
            Assert.Equal(AgentActionSpeed.Balanced, AgentSpeedPolicy.ActionSpeed);
            Assert.Equal(AgentModelSpeed.Default, AgentSpeedPolicy.ModelSpeed);

            Environment.SetEnvironmentVariable(AgentSpeedPolicy.ActionSpeedEnv, "deliberate");
            Environment.SetEnvironmentVariable(AgentSpeedPolicy.ModelSpeedEnv, "fastest");
            Assert.Equal(AgentActionSpeed.Deliberate, AgentSpeedPolicy.ActionSpeed);
            Assert.Equal(AgentModelSpeed.Fastest, AgentSpeedPolicy.ModelSpeed);
        }
        finally
        {
            Environment.SetEnvironmentVariable(AgentSpeedPolicy.ActionSpeedEnv, prevAction);
            Environment.SetEnvironmentVariable(AgentSpeedPolicy.ModelSpeedEnv, prevModel);
        }
    }
}

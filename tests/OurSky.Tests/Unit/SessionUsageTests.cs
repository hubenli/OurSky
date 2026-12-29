using OurSky.Agent;
using Xunit;

namespace OurSky.Tests.Unit;

/// <summary>C-2：会话用量跟踪与阈值策略（纯函数 + 环境变量解析；默认不启用预算）。</summary>
[Collection("EnvironmentVariables")]
public class SessionUsageTests
{
    [Fact]
    public void Record_AccumulatesTokensAndCalls()
    {
        var usage = new SessionUsage();
        usage.Record(100, 20, 1);
        usage.Record(50, 10, 2);
        Assert.Equal(150, usage.PromptTokens);
        Assert.Equal(30, usage.CompletionTokens);
        Assert.Equal(180, usage.TotalTokens);
        Assert.Equal(3, usage.ModelCalls);
    }

    [Fact]
    public void Reset_ClearsEverything()
    {
        var usage = new SessionUsage();
        usage.Record(100, 20, 1);
        usage.Reset();
        Assert.Equal(0, usage.TotalTokens);
        Assert.Equal(0, usage.ModelCalls);
    }

    [Theory]
    [InlineData(0, 0, 0)]
    [InlineData(500, 1000, 50)]
    [InlineData(750, 1000, 75)]
    [InlineData(100, 0, 0)]
    public void PercentOf_WorksAndHandlesZeroBudget(long total, long budget, double expected)
        => Assert.Equal(expected, SessionUsage.PercentOf(total, budget), 3);

    [Theory]
    [InlineData(500, 1000, 50, true)]
    [InlineData(499, 1000, 50, false)]
    [InlineData(0, 0, 50, false)]
    [InlineData(100, 1000, 0, false)]
    public void Crossed_RespectsBudgetAndPercent(long total, long budget, int percent, bool expected)
        => Assert.Equal(expected, SessionUsage.Crossed(total, budget, percent));

    [Theory]
    [InlineData(0, 1000, 50, 0)]
    [InlineData(499, 1000, 50, 0)]
    [InlineData(500, 1000, 50, 1)]
    [InlineData(999, 1000, 50, 1)]
    [InlineData(1000, 1000, 50, 2)]
    public void Level_CountsThresholdBands(long total, long budget, int percent, int expected)
        => Assert.Equal(expected, SessionUsage.Level(total, budget, percent));

    [Theory]
    [InlineData(null, 50)]
    [InlineData("", 50)]
    [InlineData("30", 30)]
    [InlineData("0", 1)]
    [InlineData("150", 100)]
    [InlineData("abc", 50)]
    public void ParsePercent_ClampsAndDefaults(string? raw, int expected)
        => Assert.Equal(expected, AgentUsagePolicy.ParsePercent(raw));

    [Fact]
    public void EnvironmentVariables_OverrideAndUnsetRestoreDefault()
    {
        var prevBudget = Environment.GetEnvironmentVariable(AgentUsagePolicy.BudgetEnv);
        var prevPercent = Environment.GetEnvironmentVariable(AgentUsagePolicy.PausePercentEnv);
        try
        {
            Environment.SetEnvironmentVariable(AgentUsagePolicy.BudgetEnv, null);
            Environment.SetEnvironmentVariable(AgentUsagePolicy.PausePercentEnv, null);
            Assert.Equal(0, AgentUsagePolicy.BudgetTokens);
            Assert.Equal(50, AgentUsagePolicy.PausePercent);

            Environment.SetEnvironmentVariable(AgentUsagePolicy.BudgetEnv, "200000");
            Environment.SetEnvironmentVariable(AgentUsagePolicy.PausePercentEnv, "25");
            Assert.Equal(200000, AgentUsagePolicy.BudgetTokens);
            Assert.Equal(25, AgentUsagePolicy.PausePercent);

            Environment.SetEnvironmentVariable(AgentUsagePolicy.BudgetEnv, "-5");
            Assert.Equal(0, AgentUsagePolicy.BudgetTokens);
        }
        finally
        {
            Environment.SetEnvironmentVariable(AgentUsagePolicy.BudgetEnv, prevBudget);
            Environment.SetEnvironmentVariable(AgentUsagePolicy.PausePercentEnv, prevPercent);
        }
    }
}

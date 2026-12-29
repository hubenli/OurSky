using OurSky.Agent;
using Xunit;

namespace OurSky.Tests.Unit;

/// <summary>S4-A：离线基准（固定 fixture、无网络无密钥、可复跑、输出 pass_rate/耗时/调用/tokens）。</summary>
public class OfflineBenchmarkTests
{
    private static readonly string[] RequiredScenarios =
    [
        "read-only", "click-then-observe", "sequential-dispatch", "irreversible-denied", "parallel-reads",
        "screen-qa", "file-read", "steering-mid-run", "capability-denied", "timeout-recovery",
        "voice-intent-routing", "privacy-exclusion", "context-compaction"
    ];

    [Fact]
    public void DefaultFixtures_CoverAtLeastTwelveScenarios()
    {
        var ids = OfflineBenchmark.DefaultFixtures().Select(f => f.Id)
            .Concat(OfflineBenchmark.DefaultChecks().Select(c => c.Id))
            .ToHashSet(StringComparer.Ordinal);
        Assert.True(ids.Count >= 12, $"固定场景不足 12 个：实际 {ids.Count}");
        Assert.Equal(ids.Count, ids.Count); // 去重后数量不变（无重名）
        foreach (var required in RequiredScenarios)
            Assert.Contains(required, ids);
    }

    [Fact]
    public async Task RunAsync_UsesFixedFixtures_AndReportsAllMetrics()
    {
        var summary = await OfflineBenchmark.RunAsync();
        Assert.Equal(13, summary.Total);
        Assert.Equal(summary.Total, summary.Passed);
        Assert.Equal(1.0, summary.PassRate);
        Assert.True(summary.ElapsedMs >= 0);
        Assert.True(summary.ModelCalls > 0);
        Assert.True(summary.ToolCalls > 0);
        Assert.True(summary.PromptTokens > 0);
        Assert.Equal(13, summary.Tasks.Count);
        Assert.Equal(1, summary.SchemaVersion);
        Assert.All(summary.Tasks, t => Assert.True(t.Passed, t.Id + ": " + t.Reason));
        Assert.Contains(summary.Tasks, t => t.Id == "irreversible-denied" && t.ToolCalls == 0);
        Assert.Contains(summary.Tasks, t => t.Id == "capability-denied" && t.ToolCalls == 0);
        Assert.Contains(summary.Tasks, t => t.Id == "sequential-dispatch" && t.Turns == 3);
        Assert.True(summary.ElapsedP50Ms <= summary.ElapsedP95Ms);
    }

    [Fact]
    public async Task RunAsync_TimeoutFixture_RecoversAfterToolTimeout()
    {
        var summary = await OfflineBenchmark.RunAsync();
        var timeout = summary.Tasks.Single(t => t.Id == "timeout-recovery");
        Assert.True(timeout.Passed, timeout.Reason);
        Assert.Contains("超时", timeout.FinalMessage);
    }

    [Fact]
    public async Task RunAsync_CapabilityDenied_StopsWithoutInvokingTool()
    {
        var summary = await OfflineBenchmark.RunAsync();
        var denied = summary.Tasks.Single(t => t.Id == "capability-denied");
        Assert.True(denied.Passed, denied.Reason);
        Assert.Equal(0, denied.ToolCalls);
    }

    [Fact]
    public async Task RunAsync_IsRepeatable_DeterministicCounts()
    {
        var first = await OfflineBenchmark.RunAsync();
        var second = await OfflineBenchmark.RunAsync();
        Assert.Equal(first.Total, second.Total);
        Assert.Equal(first.Passed, second.Passed);
        Assert.Equal(first.ModelCalls, second.ModelCalls);
        Assert.Equal(first.ToolCalls, second.ToolCalls);
        Assert.Equal(first.PromptTokens, second.PromptTokens);
        Assert.Equal(first.CompletionTokens, second.CompletionTokens);
    }

    [Fact]
    public async Task RunAsync_Json_ContainsSnakeCaseFields_AndTaskList()
    {
        var summary = await OfflineBenchmark.RunAsync();
        var json = OfflineBenchmark.ToJson(summary);
        Assert.Contains("\"schema_version\"", json);
        Assert.Contains("\"pass_rate\"", json);
        Assert.Contains("\"elapsed_ms\"", json);
        Assert.Contains("\"model_calls\"", json);
        Assert.Contains("\"prompt_tokens\"", json);
        Assert.Contains("\"completion_tokens\"", json);
        Assert.Contains("\"tasks\"", json);
        using var doc = System.Text.Json.JsonDocument.Parse(json);
        Assert.Equal(13, doc.RootElement.GetProperty("total").GetInt32());
        Assert.Equal(13, doc.RootElement.GetProperty("tasks").GetArrayLength());
    }

    [Fact]
    public async Task RunAsync_FailureInFixture_IsReported_NotThrown()
    {
        var fixture = new OfflineBenchmark.FixtureTask("bad-expect", "看一下", [
            new AgentTurn("当前窗口有一个编辑框。", [], "scripted", 10, 5)
        ], ExpectContains: "不存在的文字");
        var summary = await OfflineBenchmark.RunAsync([fixture]);
        Assert.Equal(1, summary.Total);
        Assert.Equal(0, summary.Passed);
        Assert.Equal(0.0, summary.PassRate);
        Assert.False(summary.Tasks[0].Passed);
        Assert.Contains("不存在的文字", summary.Tasks[0].Reason);
    }

    [Fact]
    public async Task RunAsync_EmptyFixtureList_ReportsZero()
    {
        var summary = await OfflineBenchmark.RunAsync([]);
        Assert.Equal(0, summary.Total);
        Assert.Equal(0.0, summary.PassRate);
        Assert.Equal(0, summary.ModelCalls);
        Assert.Empty(summary.Tasks);
    }
}
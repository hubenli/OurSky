using System.Text.Json;
using OurSky.Agent;
using Xunit;

namespace OurSky.Tests.Unit;

/// <summary>C-2：AgentLoop 每轮模型调用后回调累计 token；回调可取消（阈值暂停询问）。</summary>
public class AgentLoopUsageGateTests
{
    private sealed class ScriptedModel(params AgentTurn[] turns) : IAgentModelClient
    {
        public int Calls;
        public string Transport => "fake";

        public Task<AgentTurn> CompleteAsync(IReadOnlyList<AgentMessage> messages, IReadOnlyList<ToolDefinition> tools, CancellationToken token)
            => Task.FromResult(turns[Calls++]);
    }

    private sealed class CountingExecutor : IToolExecutor
    {
        public int Calls;
        public Task<ToolExecution> ExecuteAsync(ToolCall call, CancellationToken token)
        {
            Interlocked.Increment(ref Calls);
            return Task.FromResult(new ToolExecution(ToolOutcome.Succeeded, "done", JsonSerializer.SerializeToElement(new { ok = true })));
        }
    }

    private static AgentTurn ToolTurn(int prompt, int completion)
        => new(null, [new ToolCall("c1", "echo", JsonDocument.Parse("{}").RootElement)], "fake", prompt, completion);

    private static AgentTurn FinalTurn(int prompt, int completion)
        => new("完成", Array.Empty<ToolCall>(), "fake", prompt, completion);

    [Fact]
    public async Task UsageGate_ReceivesCumulativeTokensAfterEachModelCall()
    {
        var registry = new ToolRegistry();
        registry.Register(ToolSchemas.Define("echo", "echo", ToolRisk.ReadOnly), new CountingExecutor());
        var model = new ScriptedModel(ToolTurn(10, 5), FinalTurn(20, 7));
        var observed = new List<(long, long)>();
        var loop = new AgentLoop(model, registry, new ToolScheduler(registry),
            usageGate: (p, c, _) => { observed.Add((p, c)); return Task.CompletedTask; });

        var result = await loop.RunAsync("sys", "goal", default);

        Assert.Equal("完成", result.FinalMessage);
        Assert.Equal(new (long, long)[] { (10, 5), (30, 12) }, observed);
    }

    [Fact]
    public async Task UsageGate_CanCancel_WhenThresholdNeedsAnswer()
    {
        var registry = new ToolRegistry();
        var model = new ScriptedModel(FinalTurn(10, 5), FinalTurn(1, 1));
        using var cts = new CancellationTokenSource();
        var loop = new AgentLoop(model, registry, new ToolScheduler(registry),
            usageGate: (_, _, token) => { cts.Cancel(); token.ThrowIfCancellationRequested(); return Task.CompletedTask; });

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => loop.RunAsync("sys", "goal", cts.Token));
        Assert.Equal(1, model.Calls);
    }
}

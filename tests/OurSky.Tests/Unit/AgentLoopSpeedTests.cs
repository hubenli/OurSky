using System.Diagnostics;
using System.Text.Json;
using OurSky.Agent;
using Xunit;

namespace OurSky.Tests.Unit;

/// <summary>C-1：AgentLoop 动作速度档位。Deliberate 强制逐条派发 + 批次后稳定等待；Balanced/Fast 保持原行为。</summary>
public class AgentLoopSpeedTests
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
            return Task.FromResult(new ToolExecution(ToolOutcome.Succeeded, "done",
                JsonSerializer.SerializeToElement(new { ok = true })));
        }
    }

    private static ToolCall Call(string name, string id)
        => new(id, name, JsonDocument.Parse("{}").RootElement);

    private static (AgentLoop Loop, ScriptedModel Model, CountingExecutor Executor) Build(AgentActionSpeed? speed, params AgentTurn[] turns)
    {
        var registry = new ToolRegistry();
        var executor = new CountingExecutor();
        registry.Register(ToolSchemas.Define("write_a", "write a", ToolRisk.StateChanging), executor);
        registry.Register(ToolSchemas.Define("write_b", "write b", ToolRisk.StateChanging), executor);
        var scheduler = new ToolScheduler(registry);
        var model = new ScriptedModel(turns);
        var loop = new AgentLoop(model, registry, scheduler, actionSpeed: speed);
        return (loop, model, executor);
    }

    private static AgentTurn TwoWrites() => new(null, [Call("write_a", "c1"), Call("write_b", "c2")], "fake");
    private static AgentTurn Final() => new("完成", Array.Empty<ToolCall>(), "fake");

    [Fact]
    public async Task Balanced_BatchDispatchesBothStateChanges()
    {
        var (loop, _, executor) = Build(AgentActionSpeed.Balanced, TwoWrites(), Final());
        var result = await loop.RunAsync("sys", "goal", default);
        Assert.Equal("完成", result.FinalMessage);
        Assert.Equal(2, executor.Calls);
    }

    [Fact]
    public async Task Fast_BatchDispatchesBothStateChanges()
    {
        var (loop, _, executor) = Build(AgentActionSpeed.Fast, TwoWrites(), Final());
        var result = await loop.RunAsync("sys", "goal", default);
        Assert.Equal("完成", result.FinalMessage);
        Assert.Equal(2, executor.Calls);
    }

    [Fact]
    public async Task Deliberate_ForcesSequentialDispatch_OnlyFirstStateChangeExecutes()
    {
        var (loop, model, executor) = Build(AgentActionSpeed.Deliberate, TwoWrites(), Final());
        var result = await loop.RunAsync("sys", "goal", default);
        Assert.Equal("完成", result.FinalMessage);
        Assert.Equal(1, executor.Calls);
        var second = model.Calls == 2 ? result.Transcript.LastOrDefault(m => m.ToolName == "write_b") : null;
        Assert.NotNull(second);
        Assert.Contains("sequential_dispatch", second!.Content);
    }

    [Fact]
    public async Task Deliberate_AddsSettleDelayAfterToolBatch_BalancedDoesNot()
    {
        var swFast = Stopwatch.StartNew();
        var (fast, _, _) = Build(AgentActionSpeed.Balanced, TwoWrites(), Final());
        await fast.RunAsync("sys", "goal", default);
        swFast.Stop();

        var swDeliberate = Stopwatch.StartNew();
        var (deliberate, _, _) = Build(AgentActionSpeed.Deliberate, TwoWrites(), Final());
        await deliberate.RunAsync("sys", "goal", default);
        swDeliberate.Stop();

        Assert.True(swDeliberate.ElapsedMilliseconds >= 400,
            $"Deliberate 应至少等待约 500ms，实际 {swDeliberate.ElapsedMilliseconds}ms");
        Assert.True(swDeliberate.ElapsedMilliseconds > swFast.ElapsedMilliseconds,
            $"Deliberate({swDeliberate.ElapsedMilliseconds}ms) 应慢于 Balanced({swFast.ElapsedMilliseconds}ms)");
    }
}

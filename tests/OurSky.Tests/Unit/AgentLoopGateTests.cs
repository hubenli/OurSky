using System.Text.Json;
using OurSky.Agent;
using Xunit;

namespace OurSky.Tests.Unit;

/// <summary>边听边做：AgentLoop 在安全点（回合顶部、工具派发前）等待门控；改口在放行后进入下一回合。</summary>
public class AgentLoopGateTests
{
    private sealed class ScriptedModel(params AgentTurn[] turns) : IAgentModelClient
    {
        private readonly List<IReadOnlyList<AgentMessage>> _histories = new();
        public int Calls;
        public Action? OnCall;
        public IReadOnlyList<IReadOnlyList<AgentMessage>> Histories => _histories;
        public string Transport => "fake";

        public Task<AgentTurn> CompleteAsync(IReadOnlyList<AgentMessage> messages, IReadOnlyList<ToolDefinition> tools, CancellationToken token)
        {
            OnCall?.Invoke();
            _histories.Add(messages.ToArray());
            return Task.FromResult(turns[Calls++]);
        }
    }

    private sealed class CountingExecutor : IToolExecutor
    {
        public int Calls;
        public Task<ToolExecution> ExecuteAsync(ToolCall call, CancellationToken token)
        {
            Interlocked.Increment(ref Calls);
            return Task.FromResult(new ToolExecution(ToolOutcome.Succeeded, "echo",
                JsonSerializer.SerializeToElement(new { echoed = true })));
        }
    }

    private static ToolCall Call(string name, object args, string id = "c1")
        => new(id, name, JsonDocument.Parse(JsonSerializer.Serialize(args)).RootElement);

    private static AgentTurn ToolTurn(string name, object args, string id = "c1")
        => new(null, [Call(name, args, id)], "fake");

    private static (AgentLoop Loop, ScriptedModel Model, CountingExecutor Executor, AgentExecutionGate Gate, AgentSteering Steering)
        Build(AgentExecutionGate gate, AgentSteering? steering, params AgentTurn[] turns)
    {
        var registry = new ToolRegistry();
        var executor = new CountingExecutor();
        registry.Register(ToolSchemas.Define("echo", "echo text", ToolRisk.ReadOnly, ("text", "string", "text", true)), executor);
        var scheduler = new ToolScheduler(registry);
        var model = new ScriptedModel(turns);
        var loop = new AgentLoop(model, registry, scheduler, steering: steering, gate: gate);
        return (loop, model, executor, gate, steering ?? new AgentSteering());
    }

    [Fact]
    public async Task HoldBeforeRun_ModelIsNotCalledUntilRelease()
    {
        var gate = new AgentExecutionGate();
        var (loop, model, _, _, _) = Build(gate, null, new AgentTurn("完成", Array.Empty<ToolCall>(), "fake"));

        gate.Hold(TimeSpan.FromSeconds(30));
        var run = loop.RunAsync("sys", "goal", default);
        await Task.Delay(150);
        Assert.Equal(0, model.Calls);

        gate.Release();
        var result = await run.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal(1, model.Calls);
        Assert.Equal("完成", result.FinalMessage);
    }

    [Fact]
    public async Task HoldBeforeToolDispatch_ToolIsNotCalledUntilRelease()
    {
        var gate = new AgentExecutionGate();
        var (loop, model, executor, _, _) = Build(gate, null,
            ToolTurn("echo", new { text = "hi" }),
            new AgentTurn("完成", Array.Empty<ToolCall>(), "fake"));
        // 模型首次被调用时按住门控：回到派发前应被门控挡住。
        model.OnCall = () => { if (model.Calls == 0) gate.Hold(TimeSpan.FromSeconds(30)); };

        var run = loop.RunAsync("sys", "goal", default);
        await Task.Delay(150);
        Assert.Equal(1, model.Calls);
        Assert.Equal(0, executor.Calls);

        gate.Release();
        var result = await run.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal(2, model.Calls);
        Assert.Equal(1, executor.Calls);
        Assert.Equal("完成", result.FinalMessage);
    }

    [Fact]
    public async Task SteeringEnqueuedDuringHold_IsSeenInNextModelTurn()
    {
        var gate = new AgentExecutionGate();
        var steering = new AgentSteering();
        var (loop, model, _, _, _) = Build(gate, steering, new AgentTurn("完成", Array.Empty<ToolCall>(), "fake"));

        gate.Hold(TimeSpan.FromSeconds(30));
        var run = loop.RunAsync("sys", "goal", default);
        steering.Enqueue("改成蓝色");
        await Task.Delay(100);
        Assert.Equal(0, model.Calls);

        gate.Release();
        await run.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal(1, model.Calls);
        Assert.Contains(model.Histories[0], m => m.Content != null && m.Content.Contains("改成蓝色"));
    }

    [Fact]
    public async Task CancelWhileHeld_ThrowsOperationCanceled()
    {
        var gate = new AgentExecutionGate();
        var (loop, _, _, _, _) = Build(gate, null, new AgentTurn("完成", Array.Empty<ToolCall>(), "fake"));

        gate.Hold(TimeSpan.FromSeconds(30));
        using var cts = new CancellationTokenSource();
        var run = loop.RunAsync("sys", "goal", cts.Token);
        await Task.Delay(120);
        cts.Cancel();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => run.WaitAsync(TimeSpan.FromSeconds(5)));
    }

    [Fact]
    public async Task GateTimeout_DoesNotBlockTaskForever()
    {
        var gate = new AgentExecutionGate();
        var (loop, _, _, _, _) = Build(gate, null, new AgentTurn("完成", Array.Empty<ToolCall>(), "fake"));

        gate.Hold(TimeSpan.FromMilliseconds(150));
        var result = await loop.RunAsync("sys", "goal", default).WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal("完成", result.FinalMessage);
    }
}

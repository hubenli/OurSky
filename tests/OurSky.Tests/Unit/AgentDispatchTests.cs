using System.Text.Json;
using OurSky.Agent;
using Xunit;

namespace OurSky.Tests.Unit;

/// <summary>S1-D：逐条派发（默认关闭，打开后状态变更成功后即停、失败即停、不重放剩余）。</summary>
[Collection("EnvironmentVariables")]
public class AgentDispatchTests
{
    private sealed class RecordingExecutor : IToolExecutor
    {
        public readonly List<string> Invoked = new();
        public Task<ToolExecution> ExecuteAsync(ToolCall call, CancellationToken token)
        {
            lock (Invoked) Invoked.Add(call.Name);
            return Task.FromResult(new ToolExecution(ToolOutcome.Succeeded, "ok"));
        }
    }

    private sealed class ScriptedModel(params AgentTurn[] turns) : IAgentModelClient
    {
        public readonly List<IReadOnlyList<AgentMessage>> Histories = new();
        public int Calls;
        public string Transport => "fake";
        public Task<AgentTurn> CompleteAsync(IReadOnlyList<AgentMessage> messages, IReadOnlyList<ToolDefinition> tools, CancellationToken token)
        {
            Histories.Add(messages.ToArray());
            return Task.FromResult(turns[Calls++]);
        }
    }

    private static ToolCall Call(string id, string name)
        => new(id, name, JsonDocument.Parse("{}").RootElement);

    private static (ToolRegistry Registry, RecordingExecutor Exec) Registry(params string[] readTools)
    {
        var registry = new ToolRegistry();
        var exec = new RecordingExecutor();
        foreach (var name in readTools)
            registry.Register(new ToolDefinition(name, "read", ToolRisk.ReadOnly), exec);
        registry.Register(new ToolDefinition("act_tool", "act", ToolRisk.StateChanging), exec);
        return (registry, exec);
    }

    [Fact]
    public async Task SequentialMode_StopsAfterStateChangingSuccess_AndCancelsRemaining()
    {
        var (registry, exec) = Registry("read_tool");
        var model = new ScriptedModel(
            new AgentTurn(null, [Call("1", "act_tool"), Call("2", "read_tool")], "fake"),
            new AgentTurn("完成", [], "fake"));
        var loop = new AgentLoop(model, registry, new ToolScheduler(registry), dispatch: new AgentDispatchPolicy { Sequential = true });
        var result = await loop.RunAsync("sys", "do the thing", default);
        Assert.Equal("完成", result.FinalMessage);
        Assert.Equal(new[] { "act_tool" }, exec.Invoked.ToArray());
        Assert.Contains(model.Histories[1], m => m.Role == AgentRole.Tool && m.ToolName == "read_tool" && m.Content!.Contains("sequential_dispatch"));
    }

    [Fact]
    public async Task SequentialMode_RunsConsecutiveReads_UntilActionOrFailure()
    {
        var (registry, exec) = Registry("read_tool", "read_tool_2");
        var model = new ScriptedModel(
            new AgentTurn(null, [Call("1", "read_tool"), Call("2", "read_tool_2"), Call("3", "act_tool")], "fake"),
            new AgentTurn("完成", [], "fake"));
        var loop = new AgentLoop(model, registry, new ToolScheduler(registry), dispatch: new AgentDispatchPolicy { Sequential = true });
        await loop.RunAsync("sys", "read then act", default);
        Assert.Equal(new[] { "read_tool", "read_tool_2", "act_tool" }, exec.Invoked.ToArray());
    }

    [Fact]
    public async Task SequentialMode_FailureStopsRemaining_AndNeverReplays()
    {
        var registry = new ToolRegistry();
        var failing = new FailingExecutor();
        registry.Register(new ToolDefinition("open_app", "act", ToolRisk.StateChanging), failing);
        var exec = new RecordingExecutor();
        registry.Register(new ToolDefinition("get_ui_snapshot", "read", ToolRisk.ReadOnly), exec);
        var model = new ScriptedModel(
            new AgentTurn(null, [Call("1", "open_app"), Call("2", "get_ui_snapshot")], "fake"),
            new AgentTurn("无法打开", [], "fake"));
        var loop = new AgentLoop(model, registry, new ToolScheduler(registry), dispatch: new AgentDispatchPolicy { Sequential = true });
        var result = await loop.RunAsync("sys", "open it", default);
        Assert.Equal("无法打开", result.FinalMessage);
        Assert.Equal(1, failing.Invoked);
        Assert.Empty(exec.Invoked);
    }

    [Fact]
    public async Task SequentialMode_BlocksScriptCalls_WhenGoalDoesNotAskForScript()
    {
        var registry = new ToolRegistry();
        var exec = new RecordingExecutor();
        registry.Register(new ToolDefinition("run_python", "script", ToolRisk.StateChanging), exec);
        registry.Register(new ToolDefinition("get_ui_snapshot", "read", ToolRisk.ReadOnly), exec);
        var model = new ScriptedModel(
            new AgentTurn(null, [Call("1", "run_python"), Call("2", "get_ui_snapshot")], "fake"),
            new AgentTurn("完成", [], "fake"),
            new AgentTurn("完成", [], "fake"));
        var loop = new AgentLoop(model, registry, new ToolScheduler(registry), dispatch: new AgentDispatchPolicy { Sequential = true });
        await loop.RunAsync("sys", "打开记事本", default);
        Assert.Empty(exec.Invoked);
    }

    [Fact]
    public async Task DefaultDispatch_KeepsBatchBehaviour()
    {
        var (registry, exec) = Registry("get_ui_snapshot");
        var model = new ScriptedModel(
            new AgentTurn(null, [Call("1", "get_ui_snapshot"), Call("2", "get_ui_snapshot")], "fake"),
            new AgentTurn("完成", [], "fake"));
        // 默认不传 dispatch：两次读并行、都会执行；若逐条模式只会在第一读后继续（读不算状态变更），结果相同，
        // 因此再验证状态变更后的差异由 SequentialMode_StopsAfterStateChangingSuccess 覆盖。
        var loop = new AgentLoop(model, registry, new ToolScheduler(registry));
        await loop.RunAsync("sys", "look", default);
        Assert.Equal(2, exec.Invoked.Count);
    }

    [Fact]
    public void DispatchPolicy_DefaultsOff_AndParsesTruthyValues()
    {
        var previous = Environment.GetEnvironmentVariable(AgentDispatchPolicy.SequentialEnv);
        try
        {
            Environment.SetEnvironmentVariable(AgentDispatchPolicy.SequentialEnv, null);
            Assert.False(AgentDispatchPolicy.FromEnvironment().Sequential);
            Environment.SetEnvironmentVariable(AgentDispatchPolicy.SequentialEnv, "1");
            Assert.True(AgentDispatchPolicy.FromEnvironment().Sequential);
            Environment.SetEnvironmentVariable(AgentDispatchPolicy.SequentialEnv, "on");
            Assert.True(AgentDispatchPolicy.FromEnvironment().Sequential);
            Environment.SetEnvironmentVariable(AgentDispatchPolicy.SequentialEnv, "0");
            Assert.False(AgentDispatchPolicy.FromEnvironment().Sequential);
            Environment.SetEnvironmentVariable(AgentDispatchPolicy.SequentialEnv, "garbage");
            Assert.False(AgentDispatchPolicy.FromEnvironment().Sequential);
        }
        finally { Environment.SetEnvironmentVariable(AgentDispatchPolicy.SequentialEnv, previous); }
    }

    private sealed class FailingExecutor : IToolExecutor
    {
        public int Invoked;
        public Task<ToolExecution> ExecuteAsync(ToolCall call, CancellationToken token)
        {
            Interlocked.Increment(ref Invoked);
            return Task.FromResult(new ToolExecution(ToolOutcome.Failed, "not found"));
        }
    }
}


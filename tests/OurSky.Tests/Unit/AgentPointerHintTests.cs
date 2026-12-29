using System.Text.Json;
using OurSky.Agent;
using Xunit;

namespace OurSky.Tests.Unit;

/// <summary>S1-E：落点提示（纯描述 + 调度器 Show/Clear 顺序 + 环境开关）。</summary>
[Collection("EnvironmentVariables")]
public class AgentPointerHintTests
{
    private static ToolCall Call(string name, object args) => new("c1", name, JsonDocument.Parse(JsonSerializer.Serialize(args)).RootElement);

    [Fact]
    public void Describe_CoversCoordinateTools_AndIgnoresOthers()
    {
        var click = AgentPointerHints.Describe(Call("click_point", new { x = 250, y = 750 }));
        Assert.Equal(250, click!.NormalizedX);
        Assert.Equal(750, click.NormalizedY);
        Assert.Equal("即将点击", click.Label);

        var drag = AgentPointerHints.Describe(Call("drag", new { x1 = 10, y1 = 20, x2 = 300, y2 = 400 }));
        Assert.True(drag!.IsTrajectory);
        Assert.Equal(300, drag.EndX);
        Assert.Equal(400, drag.EndY);

        var scroll = AgentPointerHints.Describe(Call("scroll", new { x = 5, y = 6, units = 3 }));
        Assert.Equal("即将滚动", scroll!.Label);

        var control = AgentPointerHints.Describe(Call("click_control", new { name = "发送" }));
        Assert.Equal(-1, control!.NormalizedX);
        Assert.Contains("发送", control.Label);

        Assert.Null(AgentPointerHints.Describe(Call("get_ui_snapshot", new { })));
        Assert.Null(AgentPointerHints.Describe(Call("click_point", new { x = 2000, y = 10 })));
    }

    [Fact]
    public void Describe_LabelsTrajectoryForDrawing()
    {
        var hint = AgentPointerHints.Describe(Call("mouse_strokes", new { pens = Array.Empty<object>(), strokes = Array.Empty<object>() }));
        Assert.NotNull(hint);
        Assert.True(hint!.IsTrajectory);
    }

    [Fact]
    public async Task Scheduler_ShowsBeforeExecution_AndClearsAfterward()
    {
        var registry = new ToolRegistry();
        var order = new List<string>();
        var exec = new OrderExecutor(order);
        registry.Register(new ToolDefinition("click_point", "click", ToolRisk.StateChanging), exec);
        var sink = new RecordingSink(order);
        var scheduler = new ToolScheduler(registry, pointerSink: sink);
        var result = Assert.Single(await scheduler.RunBatchAsync([Call("click_point", new { x = 100, y = 200 })], default));
        Assert.Equal(ToolOutcome.Succeeded, result.Outcome);
        Assert.Equal(new[] { "show:click_point:100,200", "exec:click_point", "clear" }, order.ToArray());
    }

    [Fact]
    public async Task Scheduler_ClearsEvenWhenExecutionThrows()
    {
        var registry = new ToolRegistry();
        var order = new List<string>();
        registry.Register(new ToolDefinition("click_point", "click", ToolRisk.StateChanging), new ThrowingExecutor(order));
        var scheduler = new ToolScheduler(registry, pointerSink: new RecordingSink(order));
        var result = Assert.Single(await scheduler.RunBatchAsync([Call("click_point", new { x = 1, y = 2 })], default));
        Assert.Equal(ToolOutcome.Failed, result.Outcome);
        Assert.Equal(new[] { "show:click_point:1,2", "exec:click_point", "clear" }, order.ToArray());
    }

    [Fact]
    public async Task Scheduler_SkipsPointerForToolsWithoutCoordinates()
    {
        var registry = new ToolRegistry();
        var order = new List<string>();
        registry.Register(new ToolDefinition("get_ui_snapshot", "read", ToolRisk.ReadOnly), new OrderExecutor(order));
        var sink = new RecordingSink(order);
        var scheduler = new ToolScheduler(registry, pointerSink: sink);
        await scheduler.RunBatchAsync([Call("get_ui_snapshot", new { })], default);
        Assert.Empty(sink.Events);
        Assert.Equal(new[] { "exec:get_ui_snapshot" }, order.ToArray());
    }

    [Fact]
    public void EnvSwitch_DefaultsOff_AndAcceptsTruthy()
    {
        var previous = Environment.GetEnvironmentVariable(AgentPointerFeedback.Env);
        try
        {
            Environment.SetEnvironmentVariable(AgentPointerFeedback.Env, null);
            Assert.False(AgentPointerFeedback.Enabled);
            Environment.SetEnvironmentVariable(AgentPointerFeedback.Env, "1");
            Assert.True(AgentPointerFeedback.Enabled);
            Environment.SetEnvironmentVariable(AgentPointerFeedback.Env, "on");
            Assert.True(AgentPointerFeedback.Enabled);
            Environment.SetEnvironmentVariable(AgentPointerFeedback.Env, "0");
            Assert.False(AgentPointerFeedback.Enabled);
            Environment.SetEnvironmentVariable(AgentPointerFeedback.Env, "nope");
            Assert.False(AgentPointerFeedback.Enabled);
        }
        finally { Environment.SetEnvironmentVariable(AgentPointerFeedback.Env, previous); }
    }

    private sealed class RecordingSink(List<string> order) : IAgentPointerSink
    {
        public readonly List<string> Events = new();
        public void Show(AgentPointerHint hint)
        {
            order.Add($"show:{hint.Tool}:{hint.NormalizedX},{hint.NormalizedY}");
            Events.Add("show");
        }
        public void Clear()
        {
            order.Add("clear");
            Events.Add("clear");
        }
    }

    private sealed class OrderExecutor(List<string> order) : IToolExecutor
    {
        public Task<ToolExecution> ExecuteAsync(ToolCall call, CancellationToken token)
        {
            order.Add("exec:" + call.Name);
            return Task.FromResult(new ToolExecution(ToolOutcome.Succeeded, "ok"));
        }
    }

    private sealed class ThrowingExecutor(List<string> order) : IToolExecutor
    {
        public Task<ToolExecution> ExecuteAsync(ToolCall call, CancellationToken token)
        {
            order.Add("exec:" + call.Name);
            throw new InvalidOperationException("boom");
        }
    }
}


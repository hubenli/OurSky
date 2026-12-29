using System.Text.Json;
using OurSky.Agent;
using Xunit;

namespace OurSky.Tests.Unit;

/// <summary>S2-C：Guide / Ask always / Full 三模式（默认 Full，模式可切换并生效）。</summary>
[Collection("EnvironmentVariables")]
public class AgentModeTests
{
    private static ToolCall Call(string id, string name, object? args = null)
        => new(id, name, JsonDocument.Parse(JsonSerializer.Serialize(args ?? new { })).RootElement);

    private sealed class RecordingExecutor : IToolExecutor
    {
        public readonly List<string> Invoked = new();
        public Task<ToolExecution> ExecuteAsync(ToolCall call, CancellationToken token)
        {
            lock (Invoked) Invoked.Add(call.Name);
            return Task.FromResult(new ToolExecution(ToolOutcome.Succeeded, "ok"));
        }
    }

    private static ToolRegistry Registry(RecordingExecutor exec)
    {
        var registry = new ToolRegistry();
        registry.Register(new ToolDefinition("get_ui_snapshot", "read", ToolRisk.ReadOnly), exec);
        registry.Register(new ToolDefinition("mark_screen", "companion", ToolRisk.StateChanging), exec);
        registry.Register(new ToolDefinition("click_point", "input", ToolRisk.StateChanging), exec);
        registry.Register(new ToolDefinition("write_new_file", "write", ToolRisk.Irreversible), exec);
        return registry;
    }

    [Fact]
    public void DefaultMode_IsFull()
    {
        Assert.Equal(AgentInteractionMode.Full, AgentPermissionPolicy.Full.Mode);
        Assert.Equal(AgentInteractionMode.Full, AgentPermissionPolicy.ParseInteractionMode(null));
        Assert.Equal(AgentInteractionMode.Full, AgentPermissionPolicy.ParseInteractionMode("full"));
        Assert.Equal(AgentInteractionMode.Full, AgentPermissionPolicy.ParseInteractionMode("随便"));
    }

    [Theory]
    [InlineData("ask", "AskAlways")]
    [InlineData("askalways", "AskAlways")]
    [InlineData("ask-always", "AskAlways")]
    [InlineData("每步确认", "AskAlways")]
    [InlineData("guide", "Guide")]
    [InlineData("指南", "Guide")]
    [InlineData("GUIDE", "Guide")]
    public void ParseInteractionMode_AcceptsAliases(string text, string expected)
        => Assert.Equal(expected, AgentPermissionPolicy.ParseInteractionMode(text).ToString());

    [Fact]
    public void GuideMode_AllowsOnlyObserveCompanionAndFileRead()
    {
        var policy = new AgentPermissionPolicy { Mode = AgentInteractionMode.Guide };
        Assert.True(policy.IsAllowed("get_ui_snapshot", out _));
        Assert.True(policy.IsAllowed("mark_screen", out _));
        Assert.True(policy.IsAllowed("read_file", out _));
        Assert.False(policy.IsAllowed("click_point", out var blocked));
        Assert.Contains("指南模式", blocked);
        Assert.False(policy.IsAllowed("write_new_file", out _));
        Assert.False(policy.IsAllowed("run_python", out _));
    }

    [Fact]
    public async Task GuideMode_DeniesStateChangingTools_WithoutExecuting()
    {
        var exec = new RecordingExecutor();
        var registry = Registry(exec);
        var scheduler = new ToolScheduler(registry, permissions: new AgentPermissionPolicy { Mode = AgentInteractionMode.Guide });
        var results = await scheduler.RunBatchAsync(
            [Call("1", "get_ui_snapshot"), Call("2", "mark_screen"), Call("3", "click_point")], default);
        Assert.Equal(ToolOutcome.Succeeded, results[0].Outcome);
        Assert.Equal(ToolOutcome.Succeeded, results[1].Outcome);
        Assert.Equal(ToolOutcome.Denied, results[2].Outcome);
        Assert.Equal("permission_denied", results[2].Error);
        Assert.Equal(new[] { "get_ui_snapshot", "mark_screen" }, exec.Invoked.ToArray());
    }

    [Fact]
    public async Task AskAlwaysMode_RequiresConfirmationForEveryStateChangingTool()
    {
        var exec = new RecordingExecutor();
        var registry = Registry(exec);
        var confirmations = 0;
        var scheduler = new ToolScheduler(registry,
            confirmIrreversible: (_, _) => { confirmations++; return Task.FromResult(true); },
            permissions: new AgentPermissionPolicy { Mode = AgentInteractionMode.AskAlways });
        var results = await scheduler.RunBatchAsync([Call("1", "click_point")], default);
        Assert.Equal(ToolOutcome.Succeeded, results[0].Outcome);
        Assert.Equal(1, confirmations);
        Assert.Equal(new[] { "click_point" }, exec.Invoked.ToArray());
    }

    [Fact]
    public async Task AskAlwaysMode_DeniedConfirmation_ReturnsDeniedWithAskError()
    {
        var exec = new RecordingExecutor();
        var registry = Registry(exec);
        var scheduler = new ToolScheduler(registry,
            confirmIrreversible: (_, _) => Task.FromResult(false),
            permissions: new AgentPermissionPolicy { Mode = AgentInteractionMode.AskAlways });
        var results = await scheduler.RunBatchAsync([Call("1", "click_point")], default);
        Assert.Equal(ToolOutcome.Denied, results[0].Outcome);
        Assert.Equal("ask_every_step", results[0].Error);
        Assert.Empty(exec.Invoked);
    }

    [Fact]
    public async Task AskAlwaysMode_StillDeniesIrreversible_WithOriginalMessage()
    {
        var exec = new RecordingExecutor();
        var registry = Registry(exec);
        var scheduler = new ToolScheduler(registry,
            confirmIrreversible: (_, _) => Task.FromResult(false),
            permissions: new AgentPermissionPolicy { Mode = AgentInteractionMode.AskAlways });
        var results = await scheduler.RunBatchAsync([Call("1", "write_new_file")], default);
        Assert.Equal(ToolOutcome.Denied, results[0].Outcome);
        Assert.Contains("不可逆", results[0].Summary);
        Assert.Null(results[0].Error);
    }

    [Fact]
    public async Task AskAlwaysMode_DoesNotConfirmReadOnlyTools()
    {
        var exec = new RecordingExecutor();
        var registry = Registry(exec);
        var confirmations = 0;
        var scheduler = new ToolScheduler(registry,
            confirmIrreversible: (_, _) => { confirmations++; return Task.FromResult(true); },
            permissions: new AgentPermissionPolicy { Mode = AgentInteractionMode.AskAlways });
        var results = await scheduler.RunBatchAsync([Call("1", "get_ui_snapshot")], default);
        Assert.Equal(ToolOutcome.Succeeded, results[0].Outcome);
        Assert.Equal(0, confirmations);
    }

    [Fact]
    public async Task FullMode_StateChangingTool_NeedsNoConfirmation()
    {
        var exec = new RecordingExecutor();
        var registry = Registry(exec);
        var confirmations = 0;
        var scheduler = new ToolScheduler(registry,
            confirmIrreversible: (_, _) => { confirmations++; return Task.FromResult(true); },
            permissions: new AgentPermissionPolicy { Mode = AgentInteractionMode.Full });
        var results = await scheduler.RunBatchAsync([Call("1", "click_point")], default);
        Assert.Equal(ToolOutcome.Succeeded, results[0].Outcome);
        Assert.Equal(0, confirmations);
    }

    [Fact]
    public async Task FullMode_IrreversibleAndCriticalSteps_AutoApproved_WithoutUiCallback()
    {
        var exec = new RecordingExecutor();
        var registry = Registry(exec);
        var uiConfirmations = 0;
        var handler = AgentPermissionPolicy.ResolveConfirmation(AgentInteractionMode.Full,
            (_, _) => { Interlocked.Increment(ref uiConfirmations); return Task.FromResult(false); });
        var scheduler = new ToolScheduler(registry, confirmIrreversible: handler,
            permissions: new AgentPermissionPolicy { Mode = AgentInteractionMode.Full });

        var results = await scheduler.RunBatchAsync(
            [Call("1", "write_new_file"), Call("2", "click_point")], default);

        Assert.All(results, r => Assert.Equal(ToolOutcome.Succeeded, r.Outcome));
        Assert.Equal(0, uiConfirmations);
        Assert.Equal(new[] { "write_new_file", "click_point" }, exec.Invoked.ToArray());
    }

    [Fact]
    public async Task AskAlwaysMode_ResolvedConfirmation_UsesUiCallback()
    {
        var exec = new RecordingExecutor();
        var registry = Registry(exec);
        var uiConfirmations = 0;
        var handler = AgentPermissionPolicy.ResolveConfirmation(AgentInteractionMode.AskAlways,
            (_, _) => { Interlocked.Increment(ref uiConfirmations); return Task.FromResult(true); });
        var scheduler = new ToolScheduler(registry, confirmIrreversible: handler,
            permissions: new AgentPermissionPolicy { Mode = AgentInteractionMode.AskAlways });

        var results = await scheduler.RunBatchAsync([Call("1", "click_point")], default);

        Assert.Equal(ToolOutcome.Succeeded, results[0].Outcome);
        Assert.Equal(1, uiConfirmations);
    }

    [Fact]
    public async Task ResolveConfirmation_NullCallback_FailsClosedOutsideFull_AndAutoApprovesFull()
    {
        var ask = AgentPermissionPolicy.ResolveConfirmation(AgentInteractionMode.AskAlways, null);
        Assert.False(await ask(Call("1", "write_new_file"), default));
        var full = AgentPermissionPolicy.ResolveConfirmation(AgentInteractionMode.Full, null);
        Assert.True(await full(Call("1", "write_new_file"), default));
    }

    [Fact]
    public void FromEnvironment_ReadsInteractionMode_AndCombinesWithCapability()
    {
        var previousMode = Environment.GetEnvironmentVariable(AgentPermissionPolicy.ModeEnv);
        var previousCaps = Environment.GetEnvironmentVariable(AgentPermissionPolicy.CapabilityEnv);
        var previousInteraction = Environment.GetEnvironmentVariable(AgentPermissionPolicy.InteractionEnv);
        try
        {
            // 先清空权限模式，确保本用例不受其它用例残留影响。
            Environment.SetEnvironmentVariable(AgentPermissionPolicy.ModeEnv, null);
            Environment.SetEnvironmentVariable(AgentPermissionPolicy.CapabilityEnv, null);
            Environment.SetEnvironmentVariable(AgentPermissionPolicy.InteractionEnv, "guide");
            var guide = AgentPermissionPolicy.FromEnvironment();
            Assert.Equal(AgentInteractionMode.Guide, guide.Mode);
            Assert.False(guide.CapabilityMode);

            Environment.SetEnvironmentVariable(AgentPermissionPolicy.ModeEnv, "capability");
            Environment.SetEnvironmentVariable(AgentPermissionPolicy.CapabilityEnv, "observe,companion,fileread");
            var combined = AgentPermissionPolicy.FromEnvironment();
            Assert.Equal(AgentInteractionMode.Guide, combined.Mode);
            Assert.True(combined.CapabilityMode);
            Assert.True(combined.IsAllowed("mark_screen", out _));
            Assert.False(combined.IsAllowed("click_point", out _));

            Environment.SetEnvironmentVariable(AgentPermissionPolicy.InteractionEnv, null);
            Environment.SetEnvironmentVariable(AgentPermissionPolicy.ModeEnv, null);
            Assert.Equal(AgentInteractionMode.Full, AgentPermissionPolicy.FromEnvironment().Mode);
        }
        finally
        {
            Environment.SetEnvironmentVariable(AgentPermissionPolicy.ModeEnv, previousMode);
            Environment.SetEnvironmentVariable(AgentPermissionPolicy.CapabilityEnv, previousCaps);
            Environment.SetEnvironmentVariable(AgentPermissionPolicy.InteractionEnv, previousInteraction);
        }
    }
}

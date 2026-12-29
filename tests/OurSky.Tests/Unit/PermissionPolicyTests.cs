using System.Text.Json;
using OurSky.Agent;
using Xunit;

namespace OurSky.Tests.Unit;

/// <summary>P2-B3 / R-08：能力分级权限策略（默认完全权限不变，capability 模式按清单放行）。</summary>
[Collection("EnvironmentVariables")]
public class PermissionPolicyTests
{
    private static ToolCall Call(string id, string name)
        => new(id, name, JsonDocument.Parse("{}").RootElement);

    private sealed class FakeExecutor : IToolExecutor
    {
        public int Invoked;
        public Task<ToolExecution> ExecuteAsync(ToolCall call, CancellationToken token)
        {
            Interlocked.Increment(ref Invoked);
            return Task.FromResult(new ToolExecution(ToolOutcome.Succeeded, "ok"));
        }
    }

    private static ToolRegistry Registry(FakeExecutor observe, FakeExecutor input)
    {
        var registry = new ToolRegistry();
        registry.Register(new ToolDefinition("see_screen", "观察", ToolRisk.ReadOnly), observe);
        registry.Register(new ToolDefinition("click_point", "输入", ToolRisk.StateChanging), input);
        return registry;
    }

    [Fact]
    public async Task CapabilityMode_DeniesUngranted_AndAllowsGranted()
    {
        var observe = new FakeExecutor();
        var input = new FakeExecutor();
        var registry = Registry(observe, input);
        var policy = new AgentPermissionPolicy
        {
            CapabilityMode = true,
            Granted = new HashSet<AgentCapability> { AgentCapability.Observe }
        };
        var scheduler = new ToolScheduler(registry, permissions: policy);
        var results = await scheduler.RunBatchAsync([Call("1", "see_screen"), Call("2", "click_point")], default);
        Assert.Equal(ToolOutcome.Succeeded, results[0].Outcome);
        Assert.Equal(ToolOutcome.Denied, results[1].Outcome);
        Assert.Equal("permission_denied", results[1].Error);
        Assert.Contains("输入", results[1].Summary);
        Assert.Equal(1, observe.Invoked);
        Assert.Equal(0, input.Invoked);
    }

    [Fact]
    public async Task DefaultPolicy_IsFullAccess_NoCapabilityBlocking()
    {
        var observe = new FakeExecutor();
        var input = new FakeExecutor();
        var registry = Registry(observe, input);
        var scheduler = new ToolScheduler(registry); // 不传 permissions = 旧「完全权限」
        var results = await scheduler.RunBatchAsync([Call("1", "see_screen"), Call("2", "click_point")], default);
        Assert.Equal(ToolOutcome.Succeeded, results[0].Outcome);
        Assert.Equal(ToolOutcome.Succeeded, results[1].Outcome);
        Assert.Equal(1, input.Invoked);
    }

    [Fact]
    public async Task EmptyGrantList_DeniesEveryKnownTool_AndUnknownToolFailsClosed()
    {
        var observe = new FakeExecutor();
        var input = new FakeExecutor();
        var registry = Registry(observe, input);
        var policy = new AgentPermissionPolicy { CapabilityMode = true, Granted = new HashSet<AgentCapability>() };
        var scheduler = new ToolScheduler(registry, permissions: policy);
        var results = await scheduler.RunBatchAsync([Call("1", "see_screen")], default);
        Assert.Equal(ToolOutcome.Denied, results[0].Outcome);
        Assert.Equal(0, observe.Invoked);

        Assert.Null(AgentPermissionPolicy.CapabilityOf("unknown_tool"));
        var unknownPolicy = new AgentPermissionPolicy { CapabilityMode = true, Granted = Enum.GetValues<AgentCapability>().ToHashSet() };
        Assert.False(unknownPolicy.IsAllowed("unknown_tool", out var blockedBy));
        Assert.Equal("未登记能力", blockedBy);
    }

    [Fact]
    public void ToolToCapabilityMapping_CoversAllRegisteredTools()
    {
        var expected = new (string Name, AgentCapability Capability)[]
        {
            ("list_windows", AgentCapability.Observe), ("get_ui_snapshot", AgentCapability.Observe),
            ("find_apps", AgentCapability.Observe), ("see_screen", AgentCapability.Observe),
            ("type_text", AgentCapability.Input), ("press_hotkey", AgentCapability.Input),
            ("click_control", AgentCapability.Input), ("click_point", AgentCapability.Input),
            ("drag", AgentCapability.Input), ("scroll", AgentCapability.Input),
            ("open_app", AgentCapability.App), ("open_url", AgentCapability.App),
            ("open_folder", AgentCapability.App), ("window_state", AgentCapability.App),
            ("list_dir", AgentCapability.FileRead), ("search_files", AgentCapability.FileRead), ("read_file", AgentCapability.FileRead),
            ("write_new_file", AgentCapability.FileWrite), ("replace_text", AgentCapability.FileWrite),
            ("run_python", AgentCapability.Script), ("run_node", AgentCapability.Script),
            ("browser_open", AgentCapability.Browser), ("browser_search", AgentCapability.Browser),
            ("browser_read_page", AgentCapability.Browser), ("browser_click", AgentCapability.Browser),
            ("browser_type", AgentCapability.Browser),
            ("draw_picture", AgentCapability.Drawing), ("mouse_strokes", AgentCapability.Drawing),
            ("mark_screen", AgentCapability.Companion), ("clear_marks", AgentCapability.Companion),
            ("set_caption", AgentCapability.Companion), ("look_at_screen", AgentCapability.Companion),
            ("recall_timeline", AgentCapability.Observe)
        };
        foreach (var (name, capability) in expected)
            Assert.Equal(capability, AgentPermissionPolicy.CapabilityOf(name));
    }

    [Fact]
    public void FromEnvironment_EnablesCapabilityMode_AndParsesList()
    {
        var previousMode = Environment.GetEnvironmentVariable(AgentPermissionPolicy.ModeEnv);
        var previousCaps = Environment.GetEnvironmentVariable(AgentPermissionPolicy.CapabilityEnv);
        try
        {
            Environment.SetEnvironmentVariable(AgentPermissionPolicy.ModeEnv, "capability");
            Environment.SetEnvironmentVariable(AgentPermissionPolicy.CapabilityEnv, "observe, 脚本;browser");
            var policy = AgentPermissionPolicy.FromEnvironment();
            Assert.True(policy.CapabilityMode);
            Assert.Contains(AgentCapability.Observe, policy.Granted);
            Assert.Contains(AgentCapability.Script, policy.Granted);
            Assert.Contains(AgentCapability.Browser, policy.Granted);
            Assert.DoesNotContain(AgentCapability.Input, policy.Granted);

            Environment.SetEnvironmentVariable(AgentPermissionPolicy.ModeEnv, "");
            Assert.False(AgentPermissionPolicy.FromEnvironment().CapabilityMode);
            Assert.Contains(AgentCapability.Input, AgentPermissionPolicy.FromEnvironment().Granted);
        }
        finally
        {
            Environment.SetEnvironmentVariable(AgentPermissionPolicy.ModeEnv, previousMode);
            Environment.SetEnvironmentVariable(AgentPermissionPolicy.CapabilityEnv, previousCaps);
        }
    }
}


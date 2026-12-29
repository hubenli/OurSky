using System.Text.Json;
using OurSky.Agent;
using Xunit;

namespace OurSky.Tests.Unit;

public class ScriptPreferenceTests
{
    private sealed class ScriptedModel(params AgentTurn[] turns) : IAgentModelClient
    {
        public int Calls;
        public List<IReadOnlyList<AgentMessage>> Histories { get; } = new();
        public string Transport => "fake";
        public Task<AgentTurn> CompleteAsync(IReadOnlyList<AgentMessage> messages, IReadOnlyList<ToolDefinition> tools, CancellationToken token)
        {
            Histories.Add(messages.ToArray());
            return Task.FromResult(turns[Calls++]);
        }
    }

    private sealed class CountingExecutor : IToolExecutor
    {
        public int Calls;
        public Task<ToolExecution> ExecuteAsync(ToolCall call, CancellationToken token)
        {
            Calls++;
            return Task.FromResult(new ToolExecution(ToolOutcome.Succeeded, "ran:" + call.Name));
        }
    }

    private static ToolCall Call(string name, string id)
        => new(id, name, JsonDocument.Parse("{}").RootElement);

    [Theory]
    [InlineData("打开记事本并输入你好", false)]
    [InlineData("打开计算器计算 12+34", false)]
    [InlineData("在画图里画一棵圣诞树", false)]
    [InlineData("点击浏览器里的开始按钮", false)]
    [InlineData("在JJ象棋里下一盘棋", false)]
    [InlineData("帮我玩扫雷游戏", false)]
    [InlineData("打开应用界面点菜单", false)]
    [InlineData("用 Python 脚本计算 29×31", true)]
    [InlineData("运行脚本统计文件行数", true)]
    [InlineData("计算 29 乘以 31", true)]
    public void DesktopTasksDoNotPreferScripts_ButExplicitScriptOrCalculationStillCan(string goal, bool allowed)
        => Assert.Equal(allowed, ScriptUsePolicy.AllowsScript(goal));

    [Fact]
    public async Task NormalDesktopTask_DoesNotRunScript_AndTellsModelToControlTheComputer()
    {
        var registry = new ToolRegistry();
        var script = new CountingExecutor();
        var desktop = new CountingExecutor();
        registry.Register(ToolSchemas.Define("run_python", "script", ToolRisk.ReadOnly), script);
        registry.Register(ToolSchemas.Define("open_app", "open", ToolRisk.StateChanging), desktop);
        var model = new ScriptedModel(
            new AgentTurn(null, [Call("run_python", "s1")], "fake"),
            new AgentTurn(null, [Call("open_app", "d1")], "fake"),
            new AgentTurn("已打开记事本", [], "fake"));
        var loop = new AgentLoop(model, registry, new ToolScheduler(registry));

        var result = await loop.RunAsync("system", "打开记事本", default);

        Assert.Equal(0, script.Calls);
        Assert.Equal(1, desktop.Calls);
        Assert.Contains("已打开记事本", result.FinalMessage);
        var blocked = model.Histories[1].Single(m => m.Role == AgentRole.Tool);
        Assert.Contains("prefer_desktop_control", blocked.Content);
        Assert.Contains("open_app", blocked.Content);
    }

    [Fact]
    public async Task ExplicitScriptRequest_StillRunsScript()
    {
        var registry = new ToolRegistry();
        var script = new CountingExecutor();
        registry.Register(ToolSchemas.Define("run_python", "script", ToolRisk.ReadOnly), script);
        var model = new ScriptedModel(
            new AgentTurn(null, [Call("run_python", "s1")], "fake"),
            new AgentTurn("899", [], "fake"));
        var loop = new AgentLoop(model, registry, new ToolScheduler(registry));

        var result = await loop.RunAsync("system", "用 Python 脚本计算 29×31", default);

        Assert.Equal(1, script.Calls);
        Assert.Equal("899", result.FinalMessage);
    }
}

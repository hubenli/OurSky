using System.Text.Json;
using OurSky.Agent;
using OurSky.Vision;
using Xunit;

namespace OurSky.Tests.Unit;

/// <summary>S3-A 模型侧回溯：recall_timeline 工具（按应用/关键词/最近）与提示上下文。</summary>
[Collection("EnvironmentVariables")]
public class TimelineToolsTests
{
    private static ToolCall Call(object args)
        => new("t1", TimelineTools.ToolName, JsonDocument.Parse(JsonSerializer.Serialize(args)).RootElement);

    private static ToolRegistry Registry(out TimelineMemory memory, out TimelineTools tools)
    {
        memory = new TimelineMemory();
        tools = new TimelineTools(memory);
        var registry = new ToolRegistry();
        tools.Register(registry);
        return registry;
    }

    [Fact]
    public async Task Recent_ReturnsEntries_WithoutFilter()
    {
        var registry = Registry(out var memory, out var tools);
        memory.Add("notepad", "输入了 你好");
        memory.Add("mspaint", "画了一条线");
        var result = await tools.ExecuteAsync(Call(new { count = 10 }), default);
        Assert.Equal(ToolOutcome.Succeeded, result.Outcome);
        Assert.Contains("2 条", result.Summary);
        var entries = result.Data!.Value.GetProperty("entries");
        Assert.Equal(2, entries.GetArrayLength());
        Assert.Equal("mspaint", entries[1].GetProperty("app").GetString());
    }

    [Fact]
    public async Task ByApp_FiltersNormalizedProcessName()
    {
        var memory = new TimelineMemory();
        memory.Add("C:\\Program Files\\Notepad++\\notepad++.exe", "编辑 A");
        memory.Add("mspaint", "绘制 B");
        var tools = new TimelineTools(memory);
        var result = await tools.ExecuteAsync(Call(new { app = "notepad++" }), default);
        Assert.Contains("1 条", result.Summary);
        var entries = result.Data!.Value.GetProperty("entries");
        Assert.Equal(1, entries.GetArrayLength());
        Assert.Equal("编辑 A", entries[0].GetProperty("summary").GetString());
    }

    [Fact]
    public async Task Query_UsesSearch()
    {
        var memory = new TimelineMemory();
        memory.Add("browser", "表格里是 Apple 价格");
        memory.Add("browser", "其他内容");
        var tools = new TimelineTools(memory);
        var result = await tools.ExecuteAsync(Call(new { query = "apple" }), default);
        Assert.Contains("1 条", result.Summary);
        Assert.Contains("Apple 价格", result.Data!.Value.GetProperty("entries")[0].GetProperty("summary").GetString());
    }

    [Fact]
    public async Task NoMatch_ReturnsEmptySummary()
    {
        var memory = new TimelineMemory();
        var tools = new TimelineTools(memory);
        var result = await tools.ExecuteAsync(Call(new { app = "unknown" }), default);
        Assert.Equal(ToolOutcome.Succeeded, result.Outcome);
        Assert.Contains("没有符合条件", result.Summary);
        Assert.Equal(0, result.Data!.Value.GetProperty("count").GetInt32());
    }

    [Fact]
    public async Task Count_IsClamped()
    {
        var memory = new TimelineMemory();
        for (var i = 0; i < 5; i++) memory.Add("a", "x" + i);
        var tools = new TimelineTools(memory);
        var zero = await tools.ExecuteAsync(Call(new { count = 0 }), default);
        Assert.Equal(1, zero.Data!.Value.GetProperty("count").GetInt32());
        var huge = await tools.ExecuteAsync(Call(new { count = 100000 }), default);
        Assert.Equal(5, huge.Data!.Value.GetProperty("count").GetInt32());
    }

    [Fact]
    public void Register_OnlyReadOnlyTool_AndRespectsEnvSwitch()
    {
        var registry = Registry(out _, out _);
        Assert.True(registry.TryGet(TimelineTools.ToolName, out var def, out _));
        Assert.Equal(ToolRisk.ReadOnly, def.Risk);

        var previous = Environment.GetEnvironmentVariable(TimelineTools.Env);
        try
        {
            // 新开关默认关闭（与其它 S 开关一致）；只有显式 1/true/on 才启用。
            Environment.SetEnvironmentVariable(TimelineTools.Env, null);
            Assert.False(TimelineTools.Enabled);
            Environment.SetEnvironmentVariable(TimelineTools.Env, "off");
            Assert.False(TimelineTools.Enabled);
            Environment.SetEnvironmentVariable(TimelineTools.Env, "0");
            Assert.False(TimelineTools.Enabled);
            Environment.SetEnvironmentVariable(TimelineTools.Env, "1");
            Assert.True(TimelineTools.Enabled);
            Environment.SetEnvironmentVariable(TimelineTools.Env, "on");
            Assert.True(TimelineTools.Enabled);
            Environment.SetEnvironmentVariable(TimelineTools.Env, "true");
            Assert.True(TimelineTools.Enabled);
        }
        finally { Environment.SetEnvironmentVariable(TimelineTools.Env, previous); }
    }
}

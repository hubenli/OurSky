using System.Text.Json;
using OurSky.Agent;
using OurSky.Automation.Execution;
using Xunit;

namespace OurSky.Tests.Unit;

public class AgentGuiToolsTests
{
    [Theory]
    [InlineData("打开画图用鼠标画一棵圣诞树", true)]
    [InlineData("在画布上手绘一只猫", true)]
    [InlineData("用 Paint 绘制房子", true)]
    [InlineData("打开画图", false)]
    [InlineData("打开鼠标设置", false)]
    public void RecognizesDrawingMethod(string goal, bool expected)
        => Assert.Equal(expected, AgentTaskPolicy.WantsMouseDrawing(goal));

    [Fact]
    public void ManualDrawingNeedsPointerAndFinalVisualObservation()
    {
        var registry = new ToolRegistry();
        GuiToolSet.Register(registry, new FakeGui());
        var mouse = new MousePriority();
        new DrawingTool(mouse).Register(registry);
        new PaintStrokeTool(new WindowsGuiBackend(mouse)).Register(registry);
        registry.KeepDesktopDrawingTools();
        Assert.DoesNotContain(registry.Definitions, d => d.Name == "draw_picture");
        Assert.DoesNotContain(registry.Definitions, d => d.Name is "drag" or "click_point" or "press_hotkey");
        Assert.Contains(registry.Definitions, d => d.Name == "mouse_strokes");
        var evidence = new TaskEvidence("打开画图用鼠标画一棵树");
        ToolResult Result(string name, long windowId = 5) => new("t",name,ToolOutcome.Succeeded,"ok",0,DateTimeOffset.Now,
            Data: JsonSerializer.SerializeToElement(new { windowId }));
        evidence.Record(Result("open_app"), registry);
        evidence.Record(Result("drag"), registry);
        evidence.Record(Result("see_screen") with { Jpeg = [1] }, registry);
        Assert.NotNull(evidence.Missing);
        evidence.Record(Result("mouse_strokes"), registry);
        evidence.Record(Result("get_ui_snapshot"), registry);
        Assert.NotNull(evidence.Missing);
        evidence.Record(Result("see_screen", 42) with { Jpeg = [1] }, registry);
        Assert.NotNull(evidence.Missing);
        evidence.Record(Result("see_screen") with { Jpeg = [1] }, registry);
        Assert.Null(evidence.Missing);
        evidence.Record(Result("mouse_strokes"), registry);
        Assert.NotNull(evidence.Missing);
    }

    [Fact]
    public void MousePointsStayInSquareWithinCanvasAndInvalidBatchIsRejected()
    {
        var rect = new System.Windows.Rect(360,200,1800,1000);
        Assert.Equal((1260,700), PaintStrokeTool.Map(rect,(500,500)));
        Assert.Equal((810,250), PaintStrokeTool.Map(rect,(0,0)));
        Assert.Equal((1710,1150), PaintStrokeTool.Map(rect,(1000,1000)));
        var strokes = PaintStrokeTool.Parse(JsonSerializer.SerializeToElement(new[]{"1,2 3,4 5,6","60,4 5,10"}));
        Assert.Equal(2, strokes.Length);
        Assert.Equal((3,4),strokes[0][1]);
        var dense = PaintStrokeTool.Parse(JsonSerializer.SerializeToElement(new[]{"1,2 1,2 3,4 3,4"}));
        Assert.Equal(new[] { (1, 2), (3, 4) }, dense[0]);
        foreach (var invalid in new[]{"2,","1001,300 50,40","-1,0 100,200","1,2 3,4 5"})
            Assert.Throws<FormatException>(()=> PaintStrokeTool.Parse(JsonSerializer.SerializeToElement(new[]{"1,2 3,4",invalid})));
    }

    [Fact]
    public void GuiCoordinateFrame_MapsWindowScreenshotRelativeCoordinates_NotAlwaysPrimaryScreen()
    {
        // 日志复盘：974×1741 的小程序窗口截图，click_point(505,607) 曾按 3200×2000 主屏换算后被判窗口外。
        var frame = new GuiCoordinateFrame(974, 1741, 100, 200, 0, 0, 1, 1);

        var (x, y) = frame.MapNormalized(505, 607);

        Assert.Equal(591, x);
        Assert.Equal(1256, y);
        Assert.Equal((1073, 1940), frame.MapNormalized(1000, 1000));
        Assert.Equal((100, 200), frame.MapNormalized(0, 0));
    }

    [Theory]
    [InlineData("自己打开画图，用鼠标在画布上画一棵圣诞树", true)]
    [InlineData("画一棵圣诞树", true)]
    [InlineData("只告诉我怎么在画图中画一棵树", false)]
    [InlineData("在谷歌浏览器搜索今天的新闻并总结给我", true)]
    [InlineData("查找下载文件夹里最新的报告", true)]
    [InlineData("帮我看看这个文件在哪里然后打开", true)]
    [InlineData("只告诉我如何打开谷歌浏览器并搜索", false)]
    [InlineData("打开QQ", false)]
    public void RoutingPreservesCompoundGoals(string goal, bool expected)
        => Assert.Equal(expected, AgentTaskPolicy.NeedsTools(goal));

    [Fact]
    public void SpeechFillerDoesNotBreakLocalLaunch()
    {
        var command = DesktopCommandParser.Parse(AgentTaskPolicy.CleanSpeech("呃，给我打开谷歌浏览器。"));
        Assert.Equal("Google Chrome", command?.AppName);
    }

    [Fact]
    public async Task DrawingRendersRealPngAndRejectsBlankPicture()
    {
        static JsonElement Shape(string color) => JsonSerializer.SerializeToElement(new
        {
            layers = new[] { new { color, path = "M0 0 L500 500 L0 500 Z" } }
        });
        var bytes = await DrawingTool.RenderAsync(Shape("#126253"), default);
        Assert.Equal(new byte[] { 137, 80, 78, 71 }, bytes.Take(4).ToArray());
        await Assert.ThrowsAsync<FormatException>(() => DrawingTool.RenderAsync(Shape("#FFFFFF"), default));
    }

    private sealed class FakeGui : IGuiBackend
    {
        public readonly List<string> Calls = new();
        public Task<IReadOnlyList<GuiWindowInfo>> ListWindowsAsync(CancellationToken token)
        { Calls.Add("list_windows"); return Task.FromResult<IReadOnlyList<GuiWindowInfo>>([new("示例窗口", "demo.exe", 42)]); }
        public Task<GuiSnapshot?> GetSnapshotAsync(CancellationToken token)
        {
            Calls.Add("get_ui_snapshot");
            return Task.FromResult<GuiSnapshot?>(new GuiSnapshot(new GuiWindowInfo("示例窗口", "demo.exe", 42),
                [new AccessibleControl("发送", "Button", ["invoke"], 100, 200), new AccessibleControl("三角形", "Button", ["toggle"], 110, 210)]));
        }
        public Task<GuiActionResult> OpenAppAsync(string app, CancellationToken token) { Calls.Add("open:" + app); return Task.FromResult(new GuiActionResult(true, "opened " + app)); }
        public Task<GuiActionResult> ClickControlAsync(string name, CancellationToken token) { Calls.Add("click_control:" + name); return Task.FromResult(new GuiActionResult(true, "clicked " + name)); }
        public Task<GuiActionResult> TypeTextAsync(string text, CancellationToken token) { Calls.Add("type:" + text); return Task.FromResult(new GuiActionResult(true, "typed")); }
        public Task<GuiActionResult> PressHotkeyAsync(string chord, CancellationToken token) { Calls.Add("hotkey:" + chord); return Task.FromResult(new GuiActionResult(true, "hotkey")); }
        public Task<GuiActionResult> ClickPointAsync(int x, int y, string button, CancellationToken token) { Calls.Add($"point:{x},{y},{button}"); return Task.FromResult(new GuiActionResult(true, "point")); }
        public Task<GuiActionResult> DragAsync(int x1, int y1, int x2, int y2, CancellationToken token) { Calls.Add($"drag:{x1},{y1},{x2},{y2}"); return Task.FromResult(new GuiActionResult(true, "drag")); }
        public Task<GuiActionResult> ScrollAsync(int x, int y, int units, CancellationToken token) { Calls.Add($"scroll:{x},{y},{units}"); return Task.FromResult(new GuiActionResult(true, "scroll")); }
    }

    private static ToolCall Call(string name, object args) => new("g1", name, JsonDocument.Parse(JsonSerializer.Serialize(args)).RootElement);

    private static (ToolScheduler Scheduler, FakeGui Fake, ToolRegistry Registry) Build(Func<ToolCall, CancellationToken, Task<bool>>? confirm = null)
    {
        var fake = new FakeGui();
        var registry = new ToolRegistry();
        GuiToolSet.Register(registry, fake);
        return (new ToolScheduler(registry, confirm ?? ((_, _) => Task.FromResult(false))), fake, registry);
    }

    private static async Task<ToolResult> Run(ToolScheduler scheduler, string name, object args)
        => Assert.Single(await scheduler.RunBatchAsync([Call(name, args)], default));

    [Fact]
    public async Task WindowListAndSnapshotInSameTurnUseDifferentBackends()
    {
        var (scheduler, fake, _) = Build();
        var results = await scheduler.RunBatchAsync([Call("list_windows", new { }), Call("get_ui_snapshot", new { })], default);
        Assert.True(results[0].Data!.Value.TryGetProperty("windows", out _));
        Assert.True(results[1].Data!.Value.TryGetProperty("controls", out _));
        Assert.Contains("get_ui_snapshot", fake.Calls);
    }

    [Theory]
    [InlineData("谷歌浏览器", "Google Chrome")]
    [InlineData("chrome.exe", "Google Chrome")]
    [InlineData("Notepad", "记事本")]
    public async Task ModelAppNamesUseTheSameResolverAsLocalCommands(string alias, string canonical)
    {
        var (scheduler, fake, _) = Build();
        await Run(scheduler, "open_app", new { app = alias });
        Assert.Contains("open:" + canonical, fake.Calls);
    }

    [Fact]
    public void Registration_ExposesGuiTools_WithReadAndStateRisks()
    {
        var (_, _, registry) = Build();
        var defs = registry.Definitions.ToDictionary(d => d.Name, d => d.Risk);
        Assert.Equal(ToolRisk.ReadOnly, defs["list_windows"]);
        Assert.Equal(ToolRisk.ReadOnly, defs["get_ui_snapshot"]);
        Assert.Equal(ToolRisk.StateChanging, defs["open_app"]);
        Assert.Contains("drag", defs.Keys);
        Assert.Contains("type_text", defs.Keys);
        Assert.True(GuiToolSet.IsSensitiveLabel("发送"));
        Assert.True(GuiToolSet.IsSensitiveLabel("保存"));
        Assert.False(GuiToolSet.IsSensitiveLabel("三角形"));
    }

    [Fact]
    public async Task GuiSnapshot_ReturnsForegroundWindowAndAccessibleControlsStructured()
    {
        var (scheduler, _, _) = Build();

        var snap = await Run(scheduler, "get_ui_snapshot", new { });
        Assert.Equal(ToolOutcome.Succeeded, snap.Outcome);
        Assert.Equal("示例窗口", snap.Data!.Value.GetProperty("window").GetProperty("title").GetString());
        var controls = snap.Data!.Value.GetProperty("controls").EnumerateArray().ToList();
        Assert.Contains(controls, c => c.GetProperty("name").GetString() == "发送" && c.GetProperty("role").GetString() == "Button");

        var windows = await Run(scheduler, "list_windows", new { });
        Assert.Equal("demo.exe", windows.Data!.Value.GetProperty("windows")[0].GetProperty("executable").GetString());
    }

    [Fact]
    public async Task OrdinaryControlClick_IsAutomatic_ButSensitiveControlNeedsConfirmation()
    {
        var confirmations = 0;
        var (scheduler, fake, _) = Build((_, _) => { confirmations++; return Task.FromResult(false); });

        var ordinary = await Run(scheduler, "click_control", new { name = "三角形" });
        Assert.Equal(ToolOutcome.Succeeded, ordinary.Outcome);
        Assert.Contains("click_control:三角形", fake.Calls);
        Assert.Equal(0, confirmations);

        var sensitive = await Run(scheduler, "click_control", new { name = "发送" });
        Assert.Equal(ToolOutcome.Denied, sensitive.Outcome);
        Assert.DoesNotContain("click_control:发送", fake.Calls);
        Assert.Equal(1, confirmations);
    }

    [Theory]
    [InlineData("Ctrl+S")]
    [InlineData("Enter")]
    [InlineData("Delete")]
    [InlineData("Ctrl+V")]
    public async Task DangerousHotkey_IsConfirmed_BeforeBackend(string chord)
    {
        var (scheduler, fake, _) = Build((_, _) => Task.FromResult(false));
        var result = await Run(scheduler, "press_hotkey", new { chord });
        Assert.Equal(ToolOutcome.Denied, result.Outcome);
        Assert.DoesNotContain("hotkey:" + chord, fake.Calls);
    }

    [Theory]
    [InlineData("Ctrl+C")]
    [InlineData("Tab")]
    [InlineData("Ctrl+A")]
    public async Task OrdinaryHotkey_SendsWithoutConfirmation(string chord)
    {
        var (scheduler, fake, _) = Build();
        var result = await Run(scheduler, "press_hotkey", new { chord });
        Assert.Equal(ToolOutcome.Succeeded, result.Outcome);
        Assert.Contains("hotkey:" + chord, fake.Calls);
    }

    [Fact]
    public async Task OpenTypePointDragScroll_MapToBackendArgs_AndRejectInvalid()
    {
        var (scheduler, fake, _) = Build();
        Assert.Equal(ToolOutcome.Succeeded, (await Run(scheduler, "open_app", new { app = "画图" })).Outcome);
        Assert.Equal(ToolOutcome.Succeeded, (await Run(scheduler, "type_text", new { text = "你好 abc" })).Outcome);
        Assert.Equal(ToolOutcome.Succeeded, (await Run(scheduler, "click_point", new { x = 500, y = 600, button = "right" })).Outcome);
        Assert.Equal(ToolOutcome.Succeeded, (await Run(scheduler, "drag", new { x1 = 100, y1 = 200, x2 = 300, y2 = 400 })).Outcome);
        Assert.Equal(ToolOutcome.Succeeded, (await Run(scheduler, "scroll", new { x = 500, y = 500, units = -3 })).Outcome);
        Assert.Contains("open:画图", fake.Calls);
        Assert.Contains("type:你好 abc", fake.Calls);
        Assert.Contains("point:500,600,right", fake.Calls);
        Assert.Contains("drag:100,200,300,400", fake.Calls);
        Assert.Contains("scroll:500,500,-3", fake.Calls);

        Assert.Equal(ToolOutcome.Failed, (await Run(scheduler, "drag", new { x1 = -1, y1 = 0, x2 = 1, y2 = 1 })).Outcome);
        Assert.Equal(ToolOutcome.Failed, (await Run(scheduler, "scroll", new { x = 0, y = 0, units = 0 })).Outcome);
        Assert.Equal(ToolOutcome.Failed, (await Run(scheduler, "type_text", new { text = "bad\nline" })).Outcome);
        Assert.Equal(ToolOutcome.Failed, (await Run(scheduler, "open_app", new { app = "" })).Outcome);
    }
}

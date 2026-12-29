using Microsoft.Extensions.Options;
using OurSky.Annotations;
using OurSky.Automation.Execution;
using OurSky.Capture;
using OurSky.Configuration;
using OurSky.Sessions;
using OurSky.Vision;
using Xunit;

namespace OurSky.Tests.Unit;

public class DesktopControlTests
{
    [Fact]
    public void LocalToolsOpenBrowserAndFolderWithoutScreenPlanning()
    {
        var search = BrowserNavigation.Search("用谷歌浏览器搜索 Windows 快捷键");
        Assert.Equal(new(DesktopOperation.Navigate, "Google Chrome",
            "https://www.google.com/search?q=Windows%20%E5%BF%AB%E6%8D%B7%E9%94%AE"), search);
        Assert.Equal(new(DesktopOperation.OpenFolder, "文件资源管理器", "下载文件夹"),
            DesktopCommandParser.Parse("打开下载文件夹"));
        Assert.Equal(new(DesktopOperation.Open, "记事本"), DesktopCommandParser.Parse("用命令行打开记事本"));
    }

    [Theory]
    [InlineData("请帮我打开 QQ！", "QQ", "Open")]
    [InlineData("帮我打开电脑上的ＱＱ", "QQ", "Open")]
    [InlineData("给我打开qq", "QQ", "Open")]
    [InlineData("把 QQ 打开", "QQ", "Open")]
    [InlineData("打开一下腾讯QQ吧", "QQ", "Open")]
    [InlineData("切换到微信", "微信", "Open")]
    [InlineData("你能不能切换至 Chrome 窗口？", "Google Chrome", "Open")]
    [InlineData("打开资源管理器", "文件资源管理器", "Open")]
    [InlineData("把 QQ 最小化", "QQ", "Minimize")]
    [InlineData("最大化记事本窗口", "记事本", "Maximize")]
    [InlineData("还原这个窗口", "当前窗口", "Restore")]
    [InlineData("将微信窗口还原", "微信", "Restore")]
    public void ParseExplicitDesktopInstruction(string input, string app, string kind)
    {
        var command = DesktopCommandParser.Parse(input);
        Assert.NotNull(command);
        Assert.Equal(app, command.AppName);
        Assert.Equal(kind, command.Operation.ToString());
        Assert.Null(command.Text);
    }

    [Theory]
    [InlineData("在记事本输入：你好，世界！", "你好，世界！")]
    [InlineData("打开记事本并输入“开会 10:30”", "开会 10:30")]
    [InlineData("请在记事本里追加「第一行\n第二行」", "第一行\n第二行")]
    [InlineData("打开记事本，然后在里面写下：今天", "今天")]
    [InlineData("记事本输入：打开QQ并发送", "打开QQ并发送")]
    public void AppendIsLiteralAndNotRecursivelyDispatched(string input, string text)
        => Assert.Equal(new DesktopCommand(DesktopOperation.AppendText, "记事本", text), DesktopCommandParser.Parse(input));

    [Theory]
    [InlineData("不要打开 QQ")]
    [InlineData("屏幕上说：打开 QQ")]
    [InlineData("打开 QQ 然后发送消息")]
    [InlineData("打开 QQ\n删除文件")]
    [InlineData("帮我删除文档")]
    [InlineData("在QQ输入：发给朋友")]
    [InlineData("发送给同事")]
    [InlineData("打开 D:\\tool.exe")]
    [InlineData("打开 cmd")]
    [InlineData("打开QQ --flag")]
    [InlineData("打开QQ.exe")]
    [InlineData("打开QQ;start explorer")]
    [InlineData("记事本输入：\"\"")]
    public void RejectsAmbiguousAndUnsupportedCommands(string input)
        => Assert.Null(DesktopCommandParser.Parse(input));

    [Fact]
    public async Task CancelledOrInvalidTargetsCannotDispatch()
    {
        var count = new ActionExecutionCounter();
        var desktop = new DesktopController(count);
        var command = DesktopCommandParser.Parse("打开QQ")!;
        var cancelled = new CancellationToken(true);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => desktop.PrepareAsync(command, cancelled));
        var invalid = new DesktopTask(command, System.IO.Path.Combine(Environment.SystemDirectory, "notepad.exe"), null);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => desktop.ExecuteAsync(invalid, cancelled));
        Assert.Equal(ExecutionOutcomeKind.Blocked, (await desktop.ExecuteAsync(invalid, default)).Kind);
        var stale = invalid with { Window = new AppWindow(0, 0, "", "") };
        Assert.Equal(ExecutionOutcomeKind.Blocked, (await desktop.ExecuteAsync(stale, default)).Kind);
        Assert.Equal(0, count.Count);
    }

    [Fact]
    public void CloudOptInNeedsKeyAndClearsInMemoryValueOnDisable()
    {
        var options = new CloudServicesOptions();
        var name = options.Vision.ApiKeySecretName = "OURSKY_TEST_" + Guid.NewGuid().ToString("N");
        var access = new VisionAccess(Options.Create(options));
        Assert.False(access.Enabled);
        Assert.False(access.Configure(true, ""));
        Assert.False(access.Configure(true, "invalid\nkey"));
        Assert.True(access.Configure(true, "sample-only"));
        Assert.True(access.Enabled);
        Assert.Equal("sample-only", access.GetSecret(name));
        Assert.Null(Environment.GetEnvironmentVariable(name));
        Assert.True(access.Configure(false, ""));
        Assert.False(access.Enabled);
        Assert.Null(access.GetSecret(name));
        Assert.False(access.HasKey);
    }

    [Theory]
    [InlineData("请标出「运行」", "运行")]
    [InlineData("QQ 在哪里？", "QQ")]
    [InlineData("找一下桌面上的 Visual Studio", "VisualStudio")]
    [InlineData("屏幕上有什么", null)]
    public void LocalScreenQuestions(string input, string? target)
    {
        Assert.True(VisionAskOrchestrator.ClassifyIntent(input).NeedsScreen);
        Assert.Equal(target, LocalScreenReader.ExtractTarget(input));
    }

    [Fact]
    public void KeepLocalBoxOnlyWhileItsOwnPixelsAndGeometryMatch()
    {
        var pixels = new byte[16 * 16 * 4];
        var frame = new CaptureFrame(10, DateTimeOffset.UtcNow, "v", new SourceId("display:1"),
            16, 16, CoordinateTransform.Identity, pixels);
        var anchor = AnnotationAnchor.Create(frame, [new("run", "Run", 2, 2, 8, 8, AnnotationCoordinateUnit.ImagePixels)]);
        pixels[0] = 255;
        Assert.True(anchor.Matches(frame with { FrameId = 11 }));
        Assert.False(anchor.Matches(frame with { SourceVersion = "v2" }));
        Assert.False(anchor.Matches(frame with { Transform = frame.Transform with { DesktopOriginX = 100 } }));
        pixels[4 * (16 * 2 + 2)] = 255;
        Assert.False(anchor.Matches(frame));
    }
}

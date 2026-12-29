// P2-B2 过渡：旧 v1 执行链已标 [Obsolete]，本版本保留（一个版本后随旧链删除代码与测试）。届时移除本抑制。
#pragma warning disable CS0618
using OurSky.Sessions;
using OurSky.Vision;
using OurSky.Vision.Simulated;
using Xunit;

namespace OurSky.Tests.Unit;

public class SimulatedVisionClientTests
{
    [Fact]
    public async Task Rewrite_DoesNotRequireImage()
    {
        var client = new SimulatedVisionClient();
        var resp = await client.AskAsync(Req("请改写上一句", image: false));
        Assert.NotNull(resp.Answer);
        Assert.Null(resp.Annotations);
        Assert.Null(resp.Plan);
        Assert.Contains("纯文字", resp.Answer!.VisibleText);
    }

    [Fact]
    public async Task Locate_WithoutImage_AsksClarification()
    {
        var client = new SimulatedVisionClient();
        var resp = await client.AskAsync(Req("请标出运行按钮", image: false));
        Assert.True(resp.Answer?.NeedsClarification);
        Assert.Null(resp.Annotations);
    }

    [Fact]
    public async Task Locate_WithImage_ReturnsAnnotations()
    {
        var client = new SimulatedVisionClient();
        var resp = await client.AskAsync(Req("请标出方案和运行", image: true));
        Assert.NotNull(resp.Annotations);
        Assert.True(resp.Annotations!.Count >= 2);
        Assert.Null(resp.Plan);
    }

    [Fact]
    public async Task Plan_ReturnsPreview_NoExecution()
    {
        var client = new SimulatedVisionClient();
        var resp = await client.AskAsync(Req("请给出填好并发送的步骤", image: true));
        Assert.NotNull(resp.Plan);
        Assert.Equal(3, resp.Plan!.Steps.Count);
        Assert.Contains(resp.Plan.Steps, s => s.Sensitivity == OurSky.Automation.Authorization.ActionSensitivity.Sensitive);
        Assert.Contains("不执行", resp.Answer!.VisibleText);
    }

    [Fact]
    public async Task ExplainOnly_HasNoPlan()
    {
        var client = new SimulatedVisionClient();
        var resp = await client.AskAsync(Req("只指出发送在哪，别点击", image: true));
        Assert.Null(resp.Plan);
        Assert.NotNull(resp.Answer);
    }

    private static VisionRequest Req(string text, bool image)
        => new(
            SessionId.New(),
            TurnId.New(),
            new SourceId("display:1"),
            FrameId: 42,
            UserText: text,
            PngOrJpegImageBytes: image ? new byte[] { 1, 2, 3, 4 } : null,
            ImageMimeType: image ? "image/png" : null);
}

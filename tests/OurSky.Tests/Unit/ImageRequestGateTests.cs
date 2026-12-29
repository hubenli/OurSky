using OurSky.Capture;
using Xunit;

namespace OurSky.Tests.Unit;

public class ImageRequestGateTests
{
    [Fact]
    public void Idle_WithoutTask_DoesNotRequestCloudImage()
    {
        var gate = new ImageRequestGate();
        // 模拟静止观察：本地可有帧，但无任务
        Assert.False(gate.TryRequest(hasActiveTask: false, hasValidFrame: true, out var reason));
        Assert.Equal("no-active-task", reason);
        Assert.Equal(0, gate.CloudImageRequests);
        Assert.Equal(1, gate.DeniedNoTask);
    }

    [Fact]
    public void ActiveTask_WithoutValidFrame_Denied()
    {
        var gate = new ImageRequestGate();
        Assert.False(gate.TryRequest(hasActiveTask: true, hasValidFrame: false, out var reason));
        Assert.Equal("no-valid-frame", reason);
        Assert.Equal(0, gate.CloudImageRequests);
        Assert.Equal(1, gate.DeniedNoFrame);
    }

    [Fact]
    public void ActiveTask_WithValidFrame_CountsRequest()
    {
        var gate = new ImageRequestGate();
        Assert.True(gate.TryRequest(hasActiveTask: true, hasValidFrame: true, out _));
        Assert.True(gate.TryRequest(hasActiveTask: true, hasValidFrame: true, out _));
        Assert.Equal(2, gate.CloudImageRequests);
    }

    [Fact]
    public void Report_SeparatesCaptureAndCloudCounts()
    {
        var gate = new ImageRequestGate();
        _ = gate.TryRequest(false, true, out _);
        _ = gate.TryRequest(true, true, out _);
        var report = gate.FormatReport(new CaptureStats(10, 3, 3, 7, 0));
        Assert.Contains("cap=10", report);
        Assert.Contains("pub=3", report);
        Assert.Contains("cloudImageRequests=1", report);
        Assert.Contains("deniedNoTask=1", report);
    }
}

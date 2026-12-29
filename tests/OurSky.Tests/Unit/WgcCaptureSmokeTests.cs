using Microsoft.Extensions.Logging.Abstractions;
using OurSky.Capture;
using Xunit;

namespace OurSky.Tests.Unit;

/// <summary>真机 WGC 抓屏测试；见 RealScreenCaptureCollection 说明。</summary>
[Collection("RealScreenCapture")]
public class WgcCaptureSmokeTests
{
    [Fact]
    public async Task CaptureOne_PrimaryDisplay_ReturnsPixels()
    {
        if (!WgcInterop.IsCaptureSupported())
        {
            return; // 环境不支持则跳过
        }

        await using var svc = new WgcScreenCaptureService(NullLogger<WgcScreenCaptureService>.Instance);
        var frame = await svc.CaptureOneAsync(ObservationSourceEnumerator.PrimaryDisplay(), TimeSpan.FromSeconds(8));
        Assert.NotNull(frame);
        Assert.True(frame!.PixelWidth > 0);
        Assert.True(frame.PixelHeight > 0);
        Assert.True(frame.BgraPixels.Length >= frame.PixelWidth * frame.PixelHeight * 4);
    }
}

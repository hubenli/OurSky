using System.IO;
using OurSky.Capture;
using OurSky.Sessions;
using OurSky.Vision;
using Xunit;

namespace OurSky.Tests.Unit;

public class FrameImageTicketTests
{
    [Fact]
    public void CapturedPixels_AreEncodedIntoPng_AtFrameSize()
    {
        const int w = 4, h = 3;
        var px = new byte[w * h * 4];
        for (var i = 0; i < w * h; i++)
        {
            px[i * 4] = 10;      // B
            px[i * 4 + 1] = 20;  // G
            px[i * 4 + 2] = 30;  // R
            px[i * 4 + 3] = 255;
        }

        var frame = new CaptureFrame(3, DateTimeOffset.UtcNow, "v1", new SourceId("display:1"), w, h, CoordinateTransform.Identity, px);
        var png = FrameImageTicket.CreateForFrame(frame, out var real).ToArray();
        Assert.True(real);
        Assert.Equal(new byte[] { 137, 80, 78, 71 }, png[..4]);
        var width = (png[16] << 24) | (png[17] << 16) | (png[18] << 8) | png[19];
        var height = (png[20] << 24) | (png[21] << 16) | (png[22] << 8) | png[23];
        Assert.Equal(w, width);
        Assert.Equal(h, height);

        // 解码 IDAT 校验像素
        var idatLen = (png[33] << 24) | (png[34] << 16) | (png[35] << 8) | png[36];
        Assert.Equal("IDAT", System.Text.Encoding.ASCII.GetString(png, 37, 4));
        using var z = new System.IO.Compression.DeflateStream(new MemoryStream(png, 43, idatLen - 6), System.IO.Compression.CompressionMode.Decompress);
        using var outMs = new MemoryStream();
        z.CopyTo(outMs);
        var raw = outMs.ToArray();
        Assert.Equal(h * (1 + w * 3), raw.Length);
        Assert.Equal(30, raw[1]);
        Assert.Equal(20, raw[2]);
        Assert.Equal(10, raw[3]);
    }

    [Fact]
    public void FrameWithoutPixels_FallsBackToPlaceholder()
    {
        var frame = new CaptureFrame(3, DateTimeOffset.UtcNow, "v1", new SourceId("display:1"), 800, 600, CoordinateTransform.Identity, ReadOnlyMemory<byte>.Empty);
        var png = FrameImageTicket.CreateForFrame(frame, out var real).ToArray();
        Assert.False(real);
        var width = (png[16] << 24) | (png[17] << 16) | (png[18] << 8) | png[19];
        Assert.Equal(1, width);
    }
}

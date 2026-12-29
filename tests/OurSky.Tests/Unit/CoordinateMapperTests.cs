using OurSky.Annotations;
using OurSky.Capture;
using Xunit;

namespace OurSky.Tests.Unit;

public class CoordinateMapperTests
{
    [Fact]
    public void ImageToDesktop_And_Back_RoundTrips()
    {
        var t = new CoordinateTransform(0.5, 0.5, 10, 20, 100, 200, 1.25, 1.25);
        var desk = CoordinateMapper.ImageToDesktopPhysical(40, 60, t);
        var img = CoordinateMapper.DesktopPhysicalToImage(desk.X, desk.Y, t);
        Assert.InRange(img.X, 39.9, 40.1);
        Assert.InRange(img.Y, 59.9, 60.1);
    }

    [Fact]
    public void DesktopPhysicalToWpfDip_UsesDpi()
    {
        var t = new CoordinateTransform(1, 1, 0, 0, 0, 0, 2.0, 2.0);
        var dip = CoordinateMapper.DesktopPhysicalToWpfDip(200, 100, t);
        Assert.Equal(100, dip.X);
        Assert.Equal(50, dip.Y);
    }

    [Fact]
    public void ToWpfDip_FromImagePixels()
    {
        var t = new CoordinateTransform(1, 1, 0, 0, 50, 60, 1, 1);
        var rect = new AnnotationRect("t", "L", 10, 20, 30, 40, AnnotationCoordinateUnit.ImagePixels);
        var dip = CoordinateMapper.ToWpfDip(rect, t);
        Assert.Equal(AnnotationCoordinateUnit.WpfDip, dip.Unit);
        Assert.Equal(60, dip.X);
        Assert.Equal(80, dip.Y);
        Assert.Equal(30, dip.Width);
        Assert.Equal(40, dip.Height);
    }

    [Fact]
    public void NegativeDesktopOrigin_RoundTrips()
    {
        // 扩展屏在主屏左侧：原点为负
        var t = CoordinateMapper.FromLetterbox(
            contentWidth: 1920,
            contentHeight: 1080,
            modelWidth: 1280,
            modelHeight: 720,
            desktopOriginX: -1920,
            desktopOriginY: 0,
            dpiScaleX: 1,
            dpiScaleY: 1);

        var truth = (-1920 + 100.0, 200.0);
        var img = CoordinateMapper.DesktopPhysicalToImage(truth.Item1, truth.Item2, t);
        var back = CoordinateMapper.ImageToDesktopPhysical(img.X, img.Y, t);
        Assert.InRange(back.X, truth.Item1 - 0.01, truth.Item1 + 0.01);
        Assert.InRange(back.Y, truth.Item2 - 0.01, truth.Item2 + 0.01);
        Assert.True(img.X >= -0.5);
        Assert.True(img.X <= 1280.5);
    }

    [Fact]
    public void Letterbox_PadsAndInvertsCorners()
    {
        var t = CoordinateMapper.FromLetterbox(1000, 1000, 1280, 720, 0, 0, 1.5, 1.5);
        // scale = min(1.28, 0.72) = 0.72; padX = (1280-720)/2 = 280
        var tl = CoordinateMapper.DesktopPhysicalToImage(0, 0, t);
        var br = CoordinateMapper.DesktopPhysicalToImage(999, 999, t);
        Assert.InRange(tl.X, 279.0, 281.0);
        Assert.InRange(tl.Y, -0.5, 0.5);
        var backTl = CoordinateMapper.ImageToDesktopPhysical(tl.X, tl.Y, t);
        Assert.InRange(backTl.X, -0.01, 0.01);
        Assert.InRange(backTl.Y, -0.01, 0.01);
        var backBr = CoordinateMapper.ImageToDesktopPhysical(br.X, br.Y, t);
        Assert.InRange(backBr.X, 998.9, 999.1);
        Assert.InRange(backBr.Y, 998.9, 999.1);
    }
}

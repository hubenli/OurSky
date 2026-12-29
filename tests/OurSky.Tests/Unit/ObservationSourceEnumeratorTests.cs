using OurSky.Capture;
using OurSky.Sessions;
using Xunit;

namespace OurSky.Tests.Unit;

public class ObservationSourceEnumeratorTests
{
    [Fact]
    public void ListDisplays_ReturnsAtLeastPrimary()
    {
        var displays = ObservationSourceEnumerator.ListDisplays();
        Assert.NotEmpty(displays);
        Assert.All(displays, d => Assert.Equal(ObservationSourceKind.Display, d.Kind));
        Assert.All(displays, d => Assert.StartsWith("display:", d.Id.Value));
    }

    [Fact]
    public void ListWindows_OnlyWindowsWithTitles()
    {
        var windows = ObservationSourceEnumerator.ListWindows();
        Assert.All(windows, w =>
        {
            Assert.Equal(ObservationSourceKind.Window, w.Kind);
            Assert.StartsWith("hwnd:", w.Id.Value);
            Assert.False(string.IsNullOrWhiteSpace(w.DisplayName));
            Assert.DoesNotContain("OurSky", w.DisplayName, StringComparison.OrdinalIgnoreCase);
        });
    }

    [Fact]
    public void ListDisplayGeometries_HavePositiveSize()
    {
        var geos = ObservationSourceEnumerator.ListDisplayGeometries();
        Assert.NotEmpty(geos);
        Assert.All(geos, g =>
        {
            Assert.True(g.Width > 0);
            Assert.True(g.Height > 0);
            Assert.True(g.DpiScaleX > 0);
        });
        Assert.Contains(geos, g => g.IsPrimary);
    }

    [Fact]
    public void MultiMonitorCoordinateProbe_BuildsNonEmptyMarkdown()
    {
        var md = OurSky.Diagnostics.MultiMonitorCoordinateProbe.BuildMarkdown();
        Assert.Contains("# 多屏坐标测试表", md);
        Assert.Contains("Letterbox", md);
        Assert.Contains("显示器几何", md);
    }
}

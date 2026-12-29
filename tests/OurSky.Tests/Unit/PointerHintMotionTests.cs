using OurSky.Desktop;
using Xunit;

namespace OurSky.Tests.Unit;

/// <summary>视觉细节：落点提示淡入动效参数（S1-E 提示层；开关仍默认关闭）。</summary>
public class PointerHintMotionTests
{
    [Fact]
    public void FadeIn_FromZeroToOne_WithConfiguredDuration()
    {
        var animation = PointerHintMotion.FadeIn();
        Assert.Equal(0.0, animation.From);
        Assert.Equal(1.0, animation.To);
        Assert.Equal(TimeSpan.FromMilliseconds(PointerHintMotion.FadeInMs), animation.Duration);
        Assert.True(PointerHintMotion.FadeInMs > 0);
    }
}

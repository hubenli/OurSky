using OurSky.Agent;
using Xunit;

namespace OurSky.Tests.Unit;

/// <summary>P2-B5：任务绑定目标窗口；切屏只改观察来源，不取消任务、不改目标窗口。</summary>
public class TaskBindingTests
{
    [Fact]
    public void WithDisplay_ChangesOnlySourceDisplay_KeepsWindowBinding()
    {
        var binding = TaskBinding.FromWindow(0x1234, "无标题 - Notepad");
        Assert.Null(binding.SourceDisplayId);
        var switched = binding.WithDisplay(42);
        Assert.Equal(42, switched.SourceDisplayId);
        Assert.Equal(binding.WindowHandle, switched.WindowHandle);
        Assert.Equal(binding.WindowTitle, switched.WindowTitle);
        Assert.True(switched.StillTargets(0x1234));
        Assert.False(switched.StillTargets(0x9999));
    }

    [Fact]
    public void WithDisplay_IsIdempotent_ForSameDisplay()
    {
        var once = TaskBinding.FromWindow(7, "w").WithDisplay(1);
        var twice = once.WithDisplay(1).WithDisplay(1);
        Assert.Equal(once, twice);
    }

    [Fact]
    public void FromWindow_TrimsNothing_AndNullTitleIsAllowed()
    {
        var binding = TaskBinding.FromWindow(0, null);
        Assert.Equal(0, binding.WindowHandle);
        Assert.Null(binding.WindowTitle);
        Assert.Equal(-1, binding.WithDisplay(-1).SourceDisplayId);
    }
}

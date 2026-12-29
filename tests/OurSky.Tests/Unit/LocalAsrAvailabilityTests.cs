using OurSky.Speech;
using Xunit;

namespace OurSky.Tests.Unit;

/// <summary>第 19 轮：本地中文识别不可用的判定与一次性提示（避免用户以为是自己没说话/没权限）。</summary>
public class LocalAsrAvailabilityTests
{
    [Fact]
    public void Accepted_Result_NeedsNoMessage()
    {
        var detail = new LocalRecognition("打开记事本", "打开记事本", 0.30f, BelowThreshold: false, NoSpeech: false);
        Assert.True(detail.Accepted);
        Assert.Null(LocalAsrAvailability.Describe(detail));
    }

    [Fact]
    public void BelowThreshold_WithRawText_DescribesConfidence()
    {
        var detail = new LocalRecognition("", "打开的清单", 0.063f, BelowThreshold: true, NoSpeech: false);
        var message = LocalAsrAvailability.Describe(detail);
        Assert.NotNull(message);
        Assert.Contains("本地中文识别不可用", message);
        Assert.Contains("0.06", message);
        Assert.Contains("0.16", message);
    }

    [Fact]
    public void BelowThreshold_NoRawText_UsesCanonicalMessage()
    {
        var detail = new LocalRecognition("", "", 0f, BelowThreshold: true, NoSpeech: true);
        Assert.Equal(LocalAsrAvailability.UnavailableMessage, LocalAsrAvailability.Describe(detail));
    }

    [Fact]
    public void NoSpeech_NotBelowThreshold_IsTreatedAsNotRecognized()
    {
        // 完全没给出结果（可能是静音）不属于「本地识别不可用」，保持原「没听清」处理。
        var detail = new LocalRecognition("", "", 0f, BelowThreshold: false, NoSpeech: true);
        Assert.Null(LocalAsrAvailability.Describe(detail));
    }

    [Fact]
    public void Once_FiresOnlyOnce_UntilReset()
    {
        var once = new LocalAsrAvailability.Once();
        Assert.False(once.Fired);
        Assert.True(once.TryFire());
        Assert.True(once.Fired);
        Assert.False(once.TryFire());
        Assert.False(once.TryFire());
        once.Reset();
        Assert.False(once.Fired);
        Assert.True(once.TryFire());
    }

    [Fact]
    public void Once_IsThreadSafe_OnlyOneWinner()
    {
        var once = new LocalAsrAvailability.Once();
        var wins = 0;
        Parallel.For(0, 1000, _ => { if (once.TryFire()) Interlocked.Increment(ref wins); });
        Assert.Equal(1, wins);
    }
}

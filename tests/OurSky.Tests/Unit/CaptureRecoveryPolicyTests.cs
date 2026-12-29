using OurSky.Capture;
using Xunit;

namespace OurSky.Tests.Unit;

public sealed class CaptureRecoveryPolicyTests
{
    private static readonly DateTimeOffset T0 = new(2026, 12, 29, 23, 0, 0, TimeSpan.Zero);

    [Fact]
    public void Watchdog_ExpiresAfterTimeout_AndResetsOnFrameSeen()
    {
        var policy = new CaptureRecoveryPolicy(watchdogTimeout: TimeSpan.FromSeconds(5));
        policy.Reset(T0);
        Assert.False(policy.WatchdogExpired(T0.AddSeconds(4.9)));
        Assert.True(policy.WatchdogExpired(T0.AddSeconds(5)));
        policy.NoteFrameSeen(T0.AddSeconds(4));
        Assert.False(policy.WatchdogExpired(T0.AddSeconds(8)));
        Assert.True(policy.WatchdogExpired(T0.AddSeconds(9)));
    }

    [Fact]
    public void WgcFrameErrors_RequireThreshold_AndSuccessResets()
    {
        var policy = new CaptureRecoveryPolicy(frameErrorThreshold: 3);
        policy.Reset(T0);
        Assert.False(policy.NoteWgcError());
        Assert.False(policy.NoteWgcError());
        Assert.Equal(2, policy.FrameErrors);
        policy.NoteFrameSuccess(T0);
        Assert.Equal(0, policy.FrameErrors);
        Assert.False(policy.NoteWgcError());
        Assert.False(policy.NoteWgcError());
        Assert.True(policy.NoteWgcError());
        Assert.Equal(0, policy.FrameErrors);
    }

    [Fact]
    public void Decide_DeadSource_IsFatal()
    {
        var policy = new CaptureRecoveryPolicy();
        policy.Reset(T0);
        Assert.Equal(CaptureRecoveryAction.FatalSourceClosed, policy.Decide(T0, sourceAlive: false));
    }

    [Fact]
    public void Decide_RebuildsUpToLimit_ThenUsesGdi()
    {
        var policy = new CaptureRecoveryPolicy(recoveryWindow: TimeSpan.FromMinutes(1), maxWgcRebuilds: 3);
        policy.Reset(T0);
        Assert.Equal(CaptureRecoveryAction.RebuildWgc, policy.Decide(T0, true));
        Assert.Equal(CaptureRecoveryAction.RebuildWgc, policy.Decide(T0.AddSeconds(1), true));
        Assert.Equal(CaptureRecoveryAction.RebuildWgc, policy.Decide(T0.AddSeconds(2), true));
        Assert.Equal(CaptureRecoveryAction.UseGdi, policy.Decide(T0.AddSeconds(3), true));
        Assert.Equal(CaptureRecoveryAction.RebuildWgc, policy.Decide(T0.AddSeconds(62), true));
    }

    [Fact]
    public void GdiFallback_RetriesWgcAfterInterval_AndClearsOnActive()
    {
        var policy = new CaptureRecoveryPolicy(wgcRetryInterval: TimeSpan.FromSeconds(30));
        policy.Reset(T0);
        Assert.False(policy.IsGdiFallback);
        policy.NoteGdiFallback(T0);
        Assert.True(policy.IsGdiFallback);
        Assert.False(policy.ShouldRetryWgc(T0.AddSeconds(29)));
        Assert.True(policy.ShouldRetryWgc(T0.AddSeconds(30)));
        policy.NoteWgcActive();
        Assert.False(policy.IsGdiFallback);
        Assert.False(policy.ShouldRetryWgc(T0.AddSeconds(60)));
    }
}

using OurSky.Capture;
using OurSky.Sessions;
using Xunit;

namespace OurSky.Tests.Unit;

public class FrameChangeTrackerTests
{
    [Fact]
    public void IdenticalFrames_AreCoalesced()
    {
        var tracker = new FrameChangeTracker();
        var pixels = new byte[16];
        var a = MakeFrame(1, pixels);
        var b = MakeFrame(2, pixels);
        Assert.True(tracker.Ingest(a, out _));
        Assert.False(tracker.Ingest(b, out _));
        Assert.Equal(a.FrameId, tracker.Latest!.FrameId);
        Assert.Equal(b.CapturedAt, tracker.Latest.CapturedAt);
        var stats = tracker.Snapshot();
        Assert.Equal(2, stats.FramesCaptured);
        Assert.Equal(1, stats.FramesPublished);
        Assert.Equal(1, stats.ChangesCoalesced);
    }

    [Fact]
    public void SamePixelsWithNewPosition_InvalidatesPreviousAnnotationFrame()
    {
        var tracker = new FrameChangeTracker();
        var pixels = new byte[16];
        var original = MakeFrame(1, pixels);
        var moved = MakeFrame(2, pixels) with
        {
            Transform = original.Transform with { DesktopOriginX = 300 }
        };

        tracker.Ingest(original, out _);
        Assert.True(tracker.Ingest(moved, out var published));
        Assert.Equal(moved.FrameId, published.FrameId);
        Assert.Equal(moved.Transform, published.Transform);
    }

    [Fact]
    public void ChangedFrames_ArePublished()
    {
        var tracker = new FrameChangeTracker();
        var a = MakeFrame(1, new byte[] { 1, 2, 3, 4, 5, 6, 7, 8, 9, 10, 11, 12, 13, 14, 15, 16 });
        var b = MakeFrame(2, new byte[] { 9, 9, 9, 9, 5, 6, 7, 8, 9, 10, 11, 12, 13, 14, 15, 16 });
        Assert.True(tracker.Ingest(a, out _));
        Assert.True(tracker.Ingest(b, out _));
        Assert.Equal(2, tracker.Snapshot().FramesPublished);
    }

    [Fact]
    public void InvalidateLatest_ClearsFrame_KeepsCounts()
    {
        var tracker = new FrameChangeTracker();
        Assert.True(tracker.Ingest(MakeFrame(1, new byte[] { 1, 2, 3, 4, 5, 6, 7, 8, 9, 10, 11, 12, 13, 14, 15, 16 }), out _));
        Assert.True(tracker.HasValidFrame);
        tracker.InvalidateLatest();
        Assert.False(tracker.HasValidFrame);
        Assert.Null(tracker.Latest);
        var stats = tracker.Snapshot();
        Assert.Equal(1, stats.FramesCaptured);
        Assert.Equal(1, stats.FramesPublished);
        Assert.Equal(1, stats.FramesDiscardedStale);
    }

    private static CaptureFrame MakeFrame(long id, byte[] pixels)
        => new(
            id,
            DateTimeOffset.UtcNow,
            "v1",
            new SourceId("display:1"),
            2,
            2,
            CoordinateTransform.Identity,
            pixels);
}

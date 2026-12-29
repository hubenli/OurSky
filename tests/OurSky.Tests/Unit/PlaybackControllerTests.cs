using Microsoft.Extensions.Logging.Abstractions;
using OurSky.Speech;
using Xunit;

namespace OurSky.Tests.Unit;

public class PlaybackControllerTests
{
    [Fact]
    public async Task BargeIn_StopsPlayback_AndBumpsGeneration()
    {
        var playback = new PlaybackController(NullLogger<PlaybackController>.Instance);
        var stopped = 0;
        playback.PlaybackStopped += (_, _) => Interlocked.Increment(ref stopped);

        var playTask = playback.StartSimulatedPlaybackAsync("hello");
        Assert.True(playback.IsPlaying);
        var genBefore = playback.Generation;

        playback.BargeInStop();
        Assert.False(playback.IsPlaying);
        Assert.True(playback.Generation > genBefore);

        await playTask;
        Assert.True(stopped >= 1);
    }
}

public class MicSessionTests
{
    [Fact]
    public async Task Open_DefaultsToSimulated()
    {
        var mic = new MicSession(NullLogger<MicSession>.Instance);
        var open = await mic.OpenAsync();
        Assert.True(open.Ok);
        Assert.True(open.Simulated);
        Assert.Equal(MicSessionState.Open, mic.State);

        await mic.StartListeningAsync();
        Assert.Equal(MicSessionState.Listening, mic.State);

        CapturedAudioSegment? seg = null;
        mic.SegmentReady += (_, s) => seg = s;
        mic.InjectSimulatedSegment(new byte[] { 1, 2, 3 }, TimeSpan.FromMilliseconds(100));
        Assert.NotNull(seg);
        Assert.True(seg!.IsSimulated);

        await mic.CloseAsync();
        Assert.Equal(MicSessionState.Idle, mic.State);
    }
}

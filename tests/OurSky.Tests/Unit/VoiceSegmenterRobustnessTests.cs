using System.Buffers.Binary;
using OurSky.Speech;
using Xunit;

namespace OurSky.Tests.Unit;

/// <summary>第 43 轮：断句抗噪（双阈值/短促噪声不触发）与更快收尾（400ms 空闲静音、播报中仍 600ms）。</summary>
public class VoiceSegmenterRobustnessTests
{
    private static byte[] Frame(short sample)
    {
        var bytes = new byte[VoiceSegmenter.FrameSize];
        for (var i = 0; i < bytes.Length; i += 2)
            BinaryPrimitives.WriteInt16LittleEndian(bytes.AsSpan(i, 2), sample);
        return bytes;
    }

    [Fact]
    public void SustainedLowNoise_DoesNotOnset()
    {
        var segmenter = new VoiceSegmenter();
        for (var i = 0; i < 25; i++)
        {
            segmenter.Push(Frame(220), false, out var onset);
            Assert.False(onset);
        }
        Assert.False(segmenter.Speaking);
    }

    [Fact]
    public void ThreeFrameBurst_DoesNotOnset_UntilConfirmed()
    {
        var segmenter = new VoiceSegmenter();
        for (var i = 0; i < 3; i++)
        {
            segmenter.Push(Frame(3000), false, out var onset);
            Assert.False(onset);
        }
        Assert.False(segmenter.Speaking);
        segmenter.Push(Frame(3000), false, out var fourth);
        Assert.True(fourth);
        Assert.True(segmenter.Speaking);
    }

    [Fact]
    public void PlaybackEcho_NeedsSustainedLoudSpeech()
    {
        var segmenter = new VoiceSegmenter();
        for (var i = 0; i < VoiceSegmenter.OnsetFramesWhilePlaying - 1; i++)
        {
            segmenter.Push(Frame(900), true, out var onset);
            Assert.False(onset);
        }
        Assert.False(segmenter.Speaking);
        segmenter.Push(Frame(900), true, out var confirmed);
        Assert.True(confirmed);
        Assert.True(segmenter.Speaking);
    }

    [Fact]
    public void IdleEndSilence_Is400ms_AndPlayingKeeps600ms()
    {
        Assert.Equal(400, VoiceSegmenter.EndSilenceFrames * 20);
        Assert.Equal(600, VoiceSegmenter.EndSilenceFramesWhilePlaying * 20);
        Assert.True(VoiceSegmenter.OnsetFramesWhilePlaying > VoiceSegmenter.OnsetFrames);
    }

    [Fact]
    public void PlayingUtterance_UsesLongerEndSilence()
    {
        var segmenter = new VoiceSegmenter();
        for (var i = 0; i < VoiceSegmenter.OnsetFramesWhilePlaying; i++)
            segmenter.Push(Frame(900), true, out _);
        Assert.True(segmenter.Speaking);
        for (var i = 0; i < VoiceSegmenter.EndSilenceFramesWhilePlaying - 1; i++)
            Assert.Null(segmenter.Push(Frame(0), true, out _));
        var wav = segmenter.Push(Frame(0), true, out _);
        Assert.NotNull(wav);
        Assert.False(segmenter.Speaking);
    }
}

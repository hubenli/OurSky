using OurSky.Speech;
using Xunit;

namespace OurSky.Tests.Unit;

/// <summary>S2-A：准流式转写（前缀先出、去重、代次丢弃、失败不终止）。</summary>
[Collection("EnvironmentVariables")]
public class StreamingTranscriberTests
{
    private static byte[] Pcm(int length) => Enumerable.Range(0, length).Select(i => (byte)(i % 251)).ToArray();

    [Fact]
    public async Task PartialFirst_ThenFinal_AndPrefixesAreDelivered()
    {
        var calls = new List<string>();
        var transcriber = new StreamingTranscriber(async (wav, _) =>
        {
            calls.Add(wav.Length.ToString());
            await Task.Yield();
            return wav.Length > 2000 ? "打开记事本然后" : "打开记事本";
        }, TimeSpan.Zero);
        var first = await transcriber.Push(Pcm(800), speaking: true, default);
        Assert.NotNull(first);
        Assert.False(first!.IsFinal);
        Assert.Equal("打开记事本", first.Text);
        // 音频没增长：不重复识别
        var again = await transcriber.Push(Pcm(800), speaking: true, default);
        Assert.Null(again);
        var final = await transcriber.Push(Pcm(2400), speaking: false, default);
        Assert.NotNull(final);
        Assert.True(final!.IsFinal);
        Assert.Equal("打开记事本然后", final.Text);
        Assert.Equal(2, calls.Count);
        Assert.Equal(1, transcriber.Partials);
        Assert.Equal(1, transcriber.Finals);
    }

    [Fact]
    public async Task PartialRespectsInterval_AndDoesNotThrash()
    {
        var calls = 0;
        var transcriber = new StreamingTranscriber((_, _) => { Interlocked.Increment(ref calls); return Task.FromResult("x"); },
            TimeSpan.FromMilliseconds(600));
        Assert.NotNull(await transcriber.Push(Pcm(400), speaking: true, default));
        Assert.Null(await transcriber.Push(Pcm(400), speaking: true, default)); // 间隔内 + 同长度
        Assert.Null(await transcriber.Push(Pcm(800), speaking: true, default)); // 间隔内
        Assert.Equal(1, Volatile.Read(ref calls));
    }

    [Fact]
    public async Task NewUtterance_DiscardsOldPartialResult()
    {
        var gate = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
        var transcriber = new StreamingTranscriber(async (_, _) => await gate.Task, TimeSpan.Zero);
        var pending = transcriber.Push(Pcm(500), speaking: true, default);
        transcriber.Begin(); // 新一段发言开始，旧代次作废
        gate.SetResult("旧的前缀");
        var result = await pending;
        Assert.Null(result);
        Assert.Equal(1, transcriber.DroppedPartials);
        Assert.Equal(0, transcriber.Partials);
    }

    [Fact]
    public void StreamingEnvSwitch_DefaultsOff_AndAcceptsTruthy()
    {
        var previous = Environment.GetEnvironmentVariable(LiveVoice.StreamingEnv);
        try
        {
            Environment.SetEnvironmentVariable(LiveVoice.StreamingEnv, null);
            Assert.False(LiveVoice.StreamingEnabled);
            Environment.SetEnvironmentVariable(LiveVoice.StreamingEnv, "1");
            Assert.True(LiveVoice.StreamingEnabled);
            Environment.SetEnvironmentVariable(LiveVoice.StreamingEnv, "on");
            Assert.True(LiveVoice.StreamingEnabled);
            Environment.SetEnvironmentVariable(LiveVoice.StreamingEnv, "0");
            Assert.False(LiveVoice.StreamingEnabled);
        }
        finally { Environment.SetEnvironmentVariable(LiveVoice.StreamingEnv, previous); }
    }

    [Fact]
    public void StreamingAuto_EnablesForCloudAsr_UnlessExplicitlyDisabled()
    {
        var previous = Environment.GetEnvironmentVariable(LiveVoice.StreamingEnv);
        try
        {
            Environment.SetEnvironmentVariable(LiveVoice.StreamingEnv, null);
            Assert.True(LiveVoice.ShouldStream(cloudAvailable: true));
            Assert.False(LiveVoice.ShouldStream(cloudAvailable: false));
            Environment.SetEnvironmentVariable(LiveVoice.StreamingEnv, "0");
            Assert.False(LiveVoice.ShouldStream(cloudAvailable: true));
            Environment.SetEnvironmentVariable(LiveVoice.StreamingEnv, "1");
            Assert.True(LiveVoice.ShouldStream(cloudAvailable: false));
        }
        finally { Environment.SetEnvironmentVariable(LiveVoice.StreamingEnv, previous); }
    }

    [Fact]
    public async Task SnapshotPcm_IncludesUtteranceAudio()
    {
        var segmenter = new VoiceSegmenter();
        var sound = Enumerable.Repeat((byte)12, 640).ToArray();
        for (var i = 0; i < 40; i++) segmenter.Push(sound, true, out _);
        Assert.True(segmenter.Speaking);
        var snapshot = segmenter.SnapshotPcm();
        Assert.True(snapshot.Length > 0);
        Assert.Equal(0, snapshot.Length % 640);
    }

    [Fact]
    public async Task RecognitionFailure_ReturnsNull_DoesNotThrow()
    {
        var transcriber = new StreamingTranscriber((_, _) => throw new InvalidOperationException("network down"), TimeSpan.Zero);
        Assert.Null(await transcriber.Push(Pcm(640), speaking: true, default));
        Assert.Equal(0, transcriber.Partials);
    }

    [Fact]
    public async Task EmptyPcm_IsIgnored()
    {
        var calls = 0;
        var transcriber = new StreamingTranscriber((_, _) => { calls++; return Task.FromResult("x"); }, TimeSpan.Zero);
        Assert.Null(await transcriber.Push(Array.Empty<byte>(), speaking: true, default));
        Assert.Null(await transcriber.Push(Array.Empty<byte>(), speaking: false, default));
        Assert.Equal(0, calls);
    }

    [Fact]
    public async Task FinalUsesFullAudio_NotPrefix()
    {
        byte[]? finalAudio = null;
        var transcriber = new StreamingTranscriber((wav, _) =>
        {
            if (wav.Length > 1200) finalAudio = wav;
            return Task.FromResult(wav.Length > 1200 ? "整句" : "前半");
        }, TimeSpan.Zero);
        await transcriber.Push(Pcm(600), speaking: true, default);
        var final = await transcriber.Push(Pcm(1600), speaking: false, default);
        Assert.NotNull(final);
        Assert.Equal("整句", final!.Text);
        Assert.NotNull(finalAudio);
        Assert.True(finalAudio!.Length > 1600); // WAV 头 + 全部 PCM
    }
}

using Microsoft.Extensions.Logging.Abstractions;
using OurSky.Speech;
using Xunit;

namespace OurSky.Tests.Unit;

public class ContinuousSpeechSessionTests
{
    private static async Task<(ContinuousSpeechSession Session, MicSession Mic, PlaybackController Playback)> CreateAsync()
    {
        var mic = new MicSession(NullLogger<MicSession>.Instance);
        var playback = new PlaybackController(NullLogger<PlaybackController>.Instance);
        var session = new ContinuousSpeechSession(mic, playback, NullLogger<ContinuousSpeechSession>.Instance);
        await session.StartAsync();
        return (session, mic, playback);
    }

    private static void Say(ContinuousSpeechSession s, string text, bool echo = false)
    {
        s.PushFrame(new SimulatedAudioFrame(0.5, TimeSpan.FromMilliseconds(300), text, echo));
        s.PushFrame(new SimulatedAudioFrame(0.5, TimeSpan.FromMilliseconds(300), null, echo));
    }

    private static void Silence(ContinuousSpeechSession s, int ms = 800)
        => s.PushFrame(new SimulatedAudioFrame(0.0, TimeSpan.FromMilliseconds(ms)));

    [Fact]
    public async Task ThreeTurns_WithoutReopeningMic()
    {
        var (s, _, _) = await CreateAsync();
        Say(s, "屏幕上");
        Silence(s); // 自然停顿后话尾
        Silence(s, 300);
        Say(s, "不要发送");
        Silence(s);
        Say(s, "第二个按钮在哪里");
        Silence(s);

        Assert.Equal(3, s.Turns.Count);
        Assert.Equal(1, s.MicOpenCount);
        Assert.True(s.IsListening);
        Assert.True(s.Turns[1].IsNegated);
        Assert.False(s.Turns[1].RequestsExecution);
    }

    [Fact]
    public async Task PureSilenceAndEcho_DoNotCreateTurns()
    {
        var (s, _, _) = await CreateAsync();
        Silence(s, 2000);
        Say(s, "助手自己的播报", echo: true);
        Silence(s);
        Assert.Empty(s.Turns);
        Assert.True(s.IgnoredEchoFrames >= 2);
    }

    [Fact]
    public async Task BargeIn_StopsPlayback_PausesTask_DropsOldAudioAndLateTranscript()
    {
        var (s, _, playback) = await CreateAsync();
        s.QueueTaskSteps(2);
        s.TryDispatchStep();

        var gen = playback.BeginChunkedPlayback();
        Assert.True(playback.EnqueueChunk(gen, new byte[] { 1 }));
        var epoch = s.BeginTranscription();
        var notified = 0;
        s.TaskPauseNotified += (_, _) => notified++;

        // 本地插话起点
        s.PushFrame(new SimulatedAudioFrame(0.6, TimeSpan.FromMilliseconds(200), "等一下"));

        Assert.False(playback.IsPlaying);
        Assert.True(s.IsTaskPaused);
        Assert.Equal(1, notified);
        Assert.NotNull(s.LastBargeIn);
        Assert.True(s.LastBargeIn!.Paused >= s.LastBargeIn.SpeechOnset);

        // 排队的旧音频不会播出
        Assert.False(playback.PlayNextChunk());
        // 晚到的旧音频块被丢弃
        Assert.False(playback.EnqueueChunk(gen, new byte[] { 2 }));
        Assert.DoesNotContain(gen, playback.PlayedChunkGenerations);

        // 晚到转写（模拟延迟 5 秒后返回）被丢弃
        Assert.False(s.DeliverTranscript(epoch, "旧的转写"));
        Assert.Contains("旧的转写", s.DroppedTranscripts);
        Assert.False(s.DeliverLateReplyAudio(epoch, gen, new byte[] { 3 }));

        // 暂停后不再派发，旧任务不自行恢复
        var before = s.DispatchedSteps;
        Assert.False(s.TryDispatchStep());
        Assert.Equal(before, s.DispatchedSteps);
        Assert.True(s.IsTaskPaused);
    }

    [Fact]
    public async Task MicDenied_And_NetworkFailure_KeepTextInteraction()
    {
        var mic = new MicSession(NullLogger<MicSession>.Instance);
        mic.SimulatePermissionDenied(true);
        var playback = new PlaybackController(NullLogger<PlaybackController>.Instance);
        var s = new ContinuousSpeechSession(mic, playback, NullLogger<ContinuousSpeechSession>.Instance);
        var open = await s.StartAsync();
        Assert.False(open.Ok);
        Assert.Equal("permission_denied", s.DegradationReason);
        Assert.True(s.TextFallbackAvailable);
        var typed = s.SubmitText("打字提问");
        Assert.Equal(SpeechTurnSource.Text, typed.Source);

        var (s2, mic2, _) = await CreateAsync();
        s2.SetNetworkDown(true);
        Say(s2, "这句识别会失败");
        Silence(s2);
        Assert.Empty(s2.Turns);
        Assert.Equal("recognition_network_failure", s2.DegradationReason);
        Assert.Equal(SpeechTurnSource.Text, s2.SubmitText("断网时打字").Source);

        mic2.SimulateDevicePresent(false);
        Assert.Equal(MicSessionState.Unavailable, mic2.State);
        Assert.True(s2.TextFallbackAvailable);
    }

    [Fact]
    public async Task LongUtterance_SplitsUnderLimit_AndReassemblesInOrder()
    {
        var (s, _, _) = await CreateAsync();
        var text = string.Concat(Enumerable.Range(0, 95).Select(i => (char)('a' + i % 26)));
        var parts = s.SplitForProtocol(text);
        Assert.All(parts, p => Assert.True(p.Text.Length <= s.MaxSegmentChars));
        var shuffled = parts.Reverse().ToArray();
        Assert.Equal(text, ContinuousSpeechSession.ReassembleSegments(shuffled));
    }
}

public class SimulatedSpeechProtocolLabTests
{
    [Fact]
    public async Task FourCombinations_Success_Failure_AndExplicitSwitch_AreRecorded()
    {
        var lab = new SimulatedSpeechProtocolLab();
        Assert.True(await lab.RunRoundAsync("你好"));

        lab.Switch(synthesis: OurSky.Configuration.SpeechProtocolKind.OpenAiCompatible);
        Assert.True(await lab.RunRoundAsync("你好"));

        lab.Switch(recognition: OurSky.Configuration.SpeechProtocolKind.OpenAiCompatible);
        Assert.True(await lab.RunRoundAsync("你好"));

        lab.Switch(synthesis: OurSky.Configuration.SpeechProtocolKind.DeepSeekNative);
        Assert.True(await lab.RunRoundAsync("你好"));

        lab.CompatibleAsr.FailWith = "network";
        Assert.False(await lab.RunRoundAsync("你好", "recognition_failure"));
        Assert.Equal(OurSky.Configuration.SpeechProtocolKind.OpenAiCompatible, lab.Recognition);

        lab.CompatibleAsr.FailWith = null;
        lab.NativeTts.FailWith = "stream_broken";
        Assert.False(await lab.RunRoundAsync("你好", "synthesis_failure"));

        Assert.All(lab.Records, r => Assert.True(r.Simulated));
        Assert.Equal(3, lab.Records.Count(r => r.Scenario == "switch"));
        Assert.Contains(lab.Records, r => !r.Success && r.Detail.Contains("no_auto_switch"));

    }
}

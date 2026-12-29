// P2-B2 过渡：旧 v1 执行链已标 [Obsolete]，本版本保留（一个版本后随旧链删除代码与测试）。届时移除本抑制。
#pragma warning disable CS0618
using Microsoft.Extensions.Logging.Abstractions;
using OurSky.Automation.Authorization;
using OurSky.Automation.Execution;
using OurSky.Sessions;
using OurSky.Speech;
using Xunit;

namespace OurSky.Tests.Unit;

/// <summary>P4 暂停通知 → P5 执行器暂停（模拟）。</summary>
public class SpeechPauseToTaskRunnerTests
{
    [Fact]
    public async Task LocalBargeInNotification_PausesRunner_NoFurtherDispatch()
    {
        using var w = new ControlledTestWindow();
        var runner = new AuthorizedTaskRunner(new InMemoryAuthorizationService(), w);
        runner.Present(new ActionPlan(TaskId.New(), SessionId.New(), "三步", "OurSky-Controlled-Test", new[]
        {
            new PlannedAction(1, ActionKind.TypeText, ActionSensitivity.Ordinary, "notes", "第一步", "已写入"),
            new PlannedAction(2, ActionKind.TypeText, ActionSensitivity.Ordinary, "notes", "第二步", "已写入"),
            new PlannedAction(3, ActionKind.TypeText, ActionSensitivity.Ordinary, "notes", "第三步", "已写入")
        }));
        runner.Approve();

        var mic = new MicSession(NullLogger<MicSession>.Instance);
        var playback = new PlaybackController(NullLogger<PlaybackController>.Instance);
        var speech = new ContinuousSpeechSession(mic, playback, NullLogger<ContinuousSpeechSession>.Instance);
        await speech.StartAsync();
        speech.TaskPauseNotified += (_, _) => runner.Pause("speech_barge_in");

        playback.BeginChunkedPlayback();
        speech.PushFrame(new SimulatedAudioFrame(0.7, TimeSpan.FromMilliseconds(200), "停"));

        Assert.Equal(TaskRunState.Paused, runner.State);
        runner.RunUntilBlocked();
        Assert.Equal(0, runner.DispatchCount);
        Assert.Equal(string.Empty, w.NotesText);

        Assert.True(runner.ResumeByUser());
        Assert.Equal(TaskRunState.Completed, runner.RunUntilBlocked());
        Assert.Equal("第一步第二步第三步", w.NotesText);
        Assert.Equal(3, runner.DispatchCount);
    }
}

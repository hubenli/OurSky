// P2-B2 过渡：旧 v1 执行链已标 [Obsolete]，本版本保留（一个版本后随旧链删除代码与测试）。届时移除本抑制。
#pragma warning disable CS0618
using Microsoft.Extensions.Logging.Abstractions;
using OurSky.Automation.Authorization;
using OurSky.Automation.Execution;
using OurSky.Sessions;
using OurSky.Speech;
using Xunit;

namespace OurSky.Tests.Unit;

/// <summary>
/// 主窗 P5 授权控制器的受控路径。只操作本进程自建的演示窗，不接触真实应用或文件。
/// </summary>
public class TaskAuthorizationControllerTests
{
    private static TaskAuthorizationController Create(
        out InMemoryAuthorizationService auth,
        out ActionExecutionCounter counter)
    {
        auth = new InMemoryAuthorizationService();
        counter = new ActionExecutionCounter();
        return new TaskAuthorizationController(auth, counter);
    }

    [Fact]
    public void ControlledDemo_BeforeApproval_IsInert_AndRejectDispatchesNothing()
    {
        using var controller = Create(out _, out var counter);
        controller.StartControlledDemo(SessionId.New());
        var window = controller.ControlledWindow!;

        Assert.True(window.OwnsTarget());
        Assert.Equal(TaskRunState.AwaitingAuthorization, controller.State);
        Assert.Equal(0, controller.DispatchCount);
        Assert.Equal(0, counter.Count);
        Assert.Equal(string.Empty, window.InputText);
        Assert.Equal(string.Empty, window.PreviewText);
        Assert.Equal(0, window.SendCount);
        Assert.Null(controller.PendingSensitive);
        Assert.Contains("尚未获授权", controller.Feedback);

        Assert.True(controller.RejectPlan());
        Assert.Equal(TaskRunState.Rejected, controller.State);
        Assert.False(controller.ApprovePlan());
        Assert.False(controller.ResumeByUser());
        Assert.False(controller.ConfirmSensitiveByUiClick());
        Assert.Equal(0, controller.DispatchCount);
        Assert.Equal(0, counter.Count);
        Assert.Equal(string.Empty, window.InputText);
        Assert.Equal(string.Empty, window.PreviewText);
        Assert.Equal(0, window.SendCount);
    }

    [Fact]
    public void Approve_RunsOrdinarySteps_StopsBeforeSend_ThenUiClickSendsExactlyOnce()
    {
        using var controller = Create(out var auth, out var counter);
        controller.StartControlledDemo(SessionId.New());
        var window = controller.ControlledWindow!;
        var plan = controller.Plan!;

        Assert.True(controller.ApprovePlan());

        Assert.Equal(TaskRunState.AwaitingSensitiveConfirmation, controller.State);
        Assert.Equal("周五复核", window.InputText);
        Assert.Equal("预览: 周五复核", window.PreviewText);
        Assert.Equal(0, window.SendCount);
        Assert.Equal(2, controller.DispatchCount);
        Assert.Equal(2, counter.Count);

        var prompt = Assert.IsType<SensitivePrompt>(controller.PendingSensitive);
        Assert.Equal(3, prompt.StepIndex);
        Assert.Equal(SensitiveEntryPoint.Button, prompt.EntryPoint);
        Assert.Contains("测试收件人", prompt.ObjectSummary);
        Assert.Contains("周五复核", prompt.ContentSummary);
        Assert.Contains("发送计数 +1", prompt.ConsequenceSummary);
        Assert.Contains("尚未派发", controller.Feedback);
        Assert.NotNull(auth.GetTaskAuthorization(plan.TaskId));

        Assert.True(controller.ConfirmSensitiveByUiClick());

        Assert.Equal(TaskRunState.Completed, controller.State);
        Assert.Equal(1, window.SendCount);
        Assert.Equal(3, controller.DispatchCount);
        Assert.Equal(3, counter.Count);
        Assert.Null(controller.PendingSensitive);
        Assert.Contains("已完成", controller.Feedback);
        Assert.Null(auth.GetTaskAuthorization(plan.TaskId));

        // 双击/重复调用：状态已离开等待确认，既不重放也不二次发送。
        Assert.False(controller.ConfirmSensitiveByUiClick());
        Assert.Equal(1, window.SendCount);
        Assert.Equal(3, controller.DispatchCount);
        Assert.Equal(3, counter.Count);
    }

    [Fact]
    public void PauseAndResume_AtSensitiveGate_NoDispatchUntilUserConfirms()
    {
        using var controller = Create(out _, out var counter);
        controller.StartControlledDemo(SessionId.New());
        var window = controller.ControlledWindow!;
        Assert.True(controller.ApprovePlan());
        Assert.Equal(2, controller.DispatchCount);

        Assert.True(controller.Pause("user_pause"));
        Assert.Equal(TaskRunState.Paused, controller.State);
        Assert.Null(controller.PendingSensitive);
        Assert.True(controller.CanResume);
        Assert.Contains("已暂停", controller.Feedback);
        Assert.False(controller.Pause()); // 重复暂停不重复记录
        Assert.Equal(0, window.SendCount);
        Assert.Equal(2, controller.DispatchCount);

        Assert.True(controller.ResumeByUser());
        Assert.Equal(TaskRunState.AwaitingSensitiveConfirmation, controller.State);
        Assert.NotNull(controller.PendingSensitive);
        Assert.Equal(0, window.SendCount);
        Assert.Equal(2, controller.DispatchCount);
        Assert.Equal(2, counter.Count);

        Assert.True(controller.ConfirmSensitiveByUiClick());
        Assert.Equal(TaskRunState.Completed, controller.State);
        Assert.Equal(1, window.SendCount);
        Assert.Equal(3, counter.Count);
    }

    [Fact]
    public void RejectSensitive_KeepsTargetUnchanged_ResumeMustAskAgain()
    {
        using var controller = Create(out _, out var counter);
        controller.StartControlledDemo(SessionId.New());
        var window = controller.ControlledWindow!;
        Assert.True(controller.ApprovePlan());

        Assert.True(controller.RejectSensitive());
        Assert.Equal(TaskRunState.Paused, controller.State);
        Assert.Null(controller.PendingSensitive);
        Assert.Equal(0, window.SendCount);
        Assert.Equal("周五复核", window.InputText);
        Assert.Equal("预览: 周五复核", window.PreviewText);
        Assert.Equal(2, controller.DispatchCount);
        Assert.Equal(2, counter.Count);
        Assert.Contains("目标保持不变", controller.Feedback);
        Assert.False(controller.ConfirmSensitiveByUiClick());

        Assert.True(controller.ResumeByUser());
        Assert.Equal(TaskRunState.AwaitingSensitiveConfirmation, controller.State);
        Assert.NotNull(controller.PendingSensitive);
        Assert.Equal(0, window.SendCount);
        Assert.Equal(2, controller.DispatchCount);

        Assert.True(controller.ConfirmSensitiveByUiClick());
        Assert.Equal(TaskRunState.Completed, controller.State);
        Assert.Equal(1, window.SendCount);
        Assert.Equal(3, counter.Count);
    }

    [Fact]
    public void RecipientChangedBeforeConfirm_InvalidatesApproval_NoSend_NoResume()
    {
        using var controller = Create(out _, out var counter);
        controller.StartControlledDemo(SessionId.New());
        var window = controller.ControlledWindow!;
        Assert.True(controller.ApprovePlan());
        Assert.Equal(TaskRunState.AwaitingSensitiveConfirmation, controller.State);

        window.SetRecipient("被替换的收件人");
        var prompt = Assert.IsType<SensitivePrompt>(controller.PendingSensitive);
        Assert.Contains("被替换的收件人", prompt.ObjectSummary);

        Assert.True(controller.ConfirmSensitiveByUiClick());

        Assert.Equal(TaskRunState.Paused, controller.State);
        Assert.Equal(0, window.SendCount);
        Assert.Equal(2, controller.DispatchCount);
        Assert.Equal(2, counter.Count);
        Assert.Null(controller.PendingSensitive);
        Assert.Contains("原授权不能继续", controller.Feedback);
        Assert.False(controller.CanResume);
        Assert.False(controller.ResumeByUser());
        Assert.Equal(TaskRunState.Paused, controller.State);
        Assert.Equal(0, window.SendCount);
        Assert.Equal(2, controller.DispatchCount);
    }

    [Fact]
    public void InputChangedBeforeConfirm_InvalidatesApproval_NoSend()
    {
        using var controller = Create(out _, out var counter);
        controller.StartControlledDemo(SessionId.New());
        var window = controller.ControlledWindow!;
        Assert.True(controller.ApprovePlan());
        Assert.Equal(TaskRunState.AwaitingSensitiveConfirmation, controller.State);
        Assert.Equal(2, counter.Count);

        window.SetInput("被替换的内容");
        var prompt = Assert.IsType<SensitivePrompt>(controller.PendingSensitive);
        Assert.Contains("被替换的内容", prompt.ContentSummary);

        Assert.True(controller.ConfirmSensitiveByUiClick());

        Assert.Equal(TaskRunState.Paused, controller.State);
        Assert.Equal(0, window.SendCount);
        Assert.Equal("被替换的内容", window.InputText); // 不把未经批准的内容发出去
        Assert.Equal(2, controller.DispatchCount);
        Assert.Equal(2, counter.Count);
        Assert.Null(controller.PendingSensitive);
        Assert.Contains("原授权不能继续", controller.Feedback);
        Assert.False(controller.CanResume);
        Assert.False(controller.ResumeByUser());
        Assert.Equal(0, window.SendCount);
    }

    [Fact]
    public void CallbackTimeoutAfterTrigger_ObservedContentStillAllowsResume_WithoutReplayingStep()
    {
        using var controller = Create(out var auth, out var counter);
        controller.StartControlledDemo(SessionId.New());
        var window = controller.ControlledWindow!;
        var taskId = controller.Plan!.TaskId;
        controller.Runner!.Faults[1] = StepFault.CallbackTimeoutAfterTrigger;

        Assert.True(controller.ApprovePlan());

        Assert.Equal(TaskRunState.Paused, controller.State);
        Assert.Equal("周五复核", window.InputText);
        Assert.Equal(string.Empty, window.PreviewText);
        Assert.Equal(1, controller.DispatchCount);
        Assert.Equal(1, counter.Count);
        Assert.True(controller.CanResume);
        Assert.Contains("结果未知", controller.Feedback);

        // 明确继续：只从第二步（预览）开始；派发只增加 1，证明第一步未被重放。
        Assert.True(controller.ResumeByUser());
        Assert.Equal(TaskRunState.AwaitingSensitiveConfirmation, controller.State);
        Assert.Equal("周五复核", window.InputText);
        Assert.Equal("预览: 周五复核", window.PreviewText);
        Assert.Equal(2, controller.DispatchCount);
        Assert.Equal(2, counter.Count);
        Assert.Equal(0, window.SendCount);

        Assert.True(controller.ConfirmSensitiveByUiClick());
        // 第一步结果未知会保留在最终报告中，所以整体报告为 PartiallyCompleted；但后续步骤确实按授权核验完成。
        Assert.Equal(TaskRunState.PartiallyCompleted, controller.State);
        Assert.Equal(1, window.SendCount);
        Assert.Equal("周五复核", window.InputText);
        Assert.Equal(3, controller.DispatchCount);
        Assert.Equal(3, counter.Count);
        Assert.Null(auth.GetTaskAuthorization(taskId)); // 终态同样撤销剩余授权
    }

    [Fact]
    public async Task LocalBargeInFromSpeechCoordinator_PausesTask_ThenExplicitResumeAndUiConfirm()
    {
        using var controller = Create(out _, out var counter);
        var hub = new SessionResourceHub(NullLogger<SessionResourceHub>.Instance);
        var sessions = new SessionCoordinator(NullLogger<SessionCoordinator>.Instance, hub);
        var mic = new MicSession(NullLogger<MicSession>.Instance);
        var vad = new SimulatedVoiceActivityDetector(NullLogger<SimulatedVoiceActivityDetector>.Instance);
        var playback = new PlaybackController(NullLogger<PlaybackController>.Instance);
        var speech = new SpeechInteractionCoordinator(
            mic, vad, playback, sessions, NullLogger<SpeechInteractionCoordinator>.Instance);

        var notified = 0;
        speech.LocalBargeIn += (_, _) =>
        {
            notified++;
            controller.Pause("speech_barge_in");
        };

        try
        {
            var open = await speech.EnsureMicAsync();
            Assert.True(open.Ok);
            Assert.True(open.Simulated);

            controller.StartControlledDemo(SessionId.New());
            var window = controller.ControlledWindow!;
            Assert.True(controller.ApprovePlan());
            Assert.Equal(TaskRunState.AwaitingSensitiveConfirmation, controller.State);
            Assert.Equal(2, controller.DispatchCount);

            vad.SimulateBargeIn();

            Assert.Equal(1, notified);
            Assert.True(speech.IsDispatchPaused);
            Assert.Equal(TaskRunState.Paused, controller.State);
            Assert.Null(controller.PendingSensitive);
            Assert.Equal(0, window.SendCount);
            Assert.Equal(2, controller.DispatchCount);
            Assert.Equal(2, counter.Count);
            Assert.Contains("本地插话", controller.Feedback);
            Assert.False(controller.ConfirmSensitiveByUiClick());

            Assert.True(controller.ResumeByUser());
            Assert.Equal(TaskRunState.AwaitingSensitiveConfirmation, controller.State);
            Assert.Equal(0, window.SendCount);
            Assert.Equal(2, controller.DispatchCount);

            Assert.True(controller.ConfirmSensitiveByUiClick());
            Assert.Equal(TaskRunState.Completed, controller.State);
            Assert.Equal(1, window.SendCount);
            Assert.Equal(3, counter.Count);
        }
        finally
        {
            await speech.ShutdownAsync();
        }
    }

    [Fact]
    public void ClosedControlledWindow_BeforeApproval_ApproveFailsWithFeedback_NoLeak()
    {
        using var controller = Create(out var auth, out var counter);
        controller.StartControlledDemo(SessionId.New());
        var window = controller.ControlledWindow!;
        var taskId = controller.Plan!.TaskId;
        window.Dispose();
        Assert.False(window.IsAlive);

        var exception = Record.Exception(() => controller.ApprovePlan());

        Assert.Null(exception);
        Assert.False(controller.ApprovePlan());
        Assert.Equal(TaskRunState.Paused, controller.State);
        Assert.Null(auth.GetTaskAuthorization(taskId));
        Assert.Equal(0, controller.DispatchCount);
        Assert.Equal(0, counter.Count);
        Assert.Contains("受控演示窗已关闭", controller.Feedback);
        Assert.False(controller.ResumeByUser());
        Assert.Contains("受控演示窗已关闭", controller.Feedback);
        Assert.Null(auth.GetTaskAuthorization(taskId));
    }

    [Fact]
    public void ClosedControlledWindow_AtSensitiveGate_ConfirmDoesNotThrow_NoSendNoLeak()
    {
        using var controller = Create(out var auth, out var counter);
        controller.StartControlledDemo(SessionId.New());
        var window = controller.ControlledWindow!;
        var taskId = controller.Plan!.TaskId;
        Assert.True(controller.ApprovePlan());
        Assert.Equal(TaskRunState.AwaitingSensitiveConfirmation, controller.State);
        Assert.Equal(2, counter.Count);
        Assert.NotNull(controller.PendingSensitive);

        window.Dispose();
        Assert.False(window.IsAlive);

        var prompt = Assert.IsType<SensitivePrompt>(controller.PendingSensitive);
        Assert.Contains("已关闭", prompt.ObjectSummary);
        Assert.Contains("不能确认", prompt.ContentSummary);

        var exception = Record.Exception(() => controller.ConfirmSensitiveByUiClick());

        Assert.Null(exception);
        Assert.Equal(TaskRunState.Paused, controller.State);
        Assert.Null(controller.PendingSensitive);
        Assert.Null(auth.GetTaskAuthorization(taskId));
        Assert.Equal(2, controller.DispatchCount);
        Assert.Equal(2, counter.Count);
        Assert.Contains("受控演示窗已关闭", controller.Feedback);
        Assert.False(controller.ResumeByUser());
        Assert.Equal(2, controller.DispatchCount);
        Assert.Equal(2, counter.Count);
    }

    [Fact]
    public void ClosedWindow_ThenPauseOrRejectSensitive_RevokesAndNeverClaimsResumable()
    {
        using (var paused = Create(out var pauseAuth, out _))
        {
            paused.StartControlledDemo(SessionId.New());
            var taskId = paused.Plan!.TaskId;
            Assert.True(paused.ApprovePlan());
            paused.ControlledWindow!.Dispose();

            Assert.False(paused.Pause("user_pause"));
            Assert.False(paused.Pause("speech_barge_in"));

            Assert.Equal(TaskRunState.Paused, paused.State);
            Assert.Null(pauseAuth.GetTaskAuthorization(taskId));
            Assert.Contains("受控演示窗已关闭", paused.Feedback);
            Assert.False(paused.CanResume);
            Assert.False(paused.CanConfirmSensitive);
        }

        using (var rejected = Create(out var rejectAuth, out _))
        {
            rejected.StartControlledDemo(SessionId.New());
            var taskId = rejected.Plan!.TaskId;
            Assert.True(rejected.ApprovePlan());
            rejected.ControlledWindow!.Dispose();

            Assert.True(rejected.RejectSensitive());

            Assert.Equal(TaskRunState.Paused, rejected.State);
            Assert.Null(rejectAuth.GetTaskAuthorization(taskId));
            Assert.Contains("受控演示窗已关闭", rejected.Feedback);
            Assert.False(rejected.CanResume);
            Assert.Null(rejected.PendingSensitive);
        }
    }

    [Fact]
    public void TargetUnavailableFault_IsNotReportedAsClosedWindow_AndCanResumeWhenFaultRemoved()
    {
        using var controller = Create(out var auth, out _);
        controller.StartControlledDemo(SessionId.New());
        var window = controller.ControlledWindow!;
        var taskId = controller.Plan!.TaskId;
        controller.Runner!.Faults[1] = StepFault.TargetUnavailable;

        Assert.True(controller.ApprovePlan());

        Assert.Equal(TaskRunState.Paused, controller.State);
        Assert.DoesNotContain("已关闭", controller.Feedback);
        Assert.True(controller.CanResume);
        Assert.True(controller.CanConfirmSensitive == false); // 尚未到达敏感确认
        Assert.NotNull(auth.GetTaskAuthorization(taskId));
        Assert.Equal(0, controller.DispatchCount);
        Assert.Equal(string.Empty, window.InputText);

        controller.Runner.Faults.Remove(1);
        Assert.True(controller.ResumeByUser());
        Assert.Equal("周五复核", window.InputText);
        Assert.Equal(TaskRunState.AwaitingSensitiveConfirmation, controller.State);
        Assert.Equal(2, controller.DispatchCount);
    }

    [Fact]
    public void PartialInputTerminal_RevokesAuth_IsNotCancellable_ButNewControlledDemoCanReplaceIt()
    {
        using var controller = Create(out var auth, out var counter);
        controller.StartControlledDemo(SessionId.New());
        var oldTaskId = controller.Plan!.TaskId;
        controller.Runner!.Faults[1] = StepFault.PartialInput;

        Assert.True(controller.ApprovePlan());

        Assert.Equal(TaskRunState.PartiallyCompleted, controller.State);
        Assert.Equal(1, controller.DispatchCount);
        Assert.Equal(1, counter.Count);
        Assert.Null(auth.GetTaskAuthorization(oldTaskId));
        Assert.Contains("不会重放", controller.Feedback);
        Assert.False(controller.CancelTask("user_cancel"));
        Assert.Equal(TaskRunState.PartiallyCompleted, controller.State);
        Assert.False(controller.ResumeByUser());
        Assert.Null(auth.GetTaskAuthorization(oldTaskId));

        // 终态旧任务不能再运行，但“受控演示”必须能够清理并开启全新的受控窗。
        Assert.True(controller.StartControlledDemo(SessionId.New()));
        Assert.Equal(TaskRunState.AwaitingAuthorization, controller.State);
        Assert.Equal(0, controller.DispatchCount);
        Assert.Equal(1, controller.ExecutionCount); // 全局累计保留已发生的 1 次派发，不冒充回滚
        Assert.NotEqual(oldTaskId, controller.Plan!.TaskId);
        Assert.Null(auth.GetTaskAuthorization(oldTaskId));
    }

    [Fact]
    public void Dispose_CancelsUnfinishedTask_RevokesAuthorization_AndReleasesControlledWindow()
    {
        var controller = Create(out var auth, out _);
        controller.StartControlledDemo(SessionId.New());
        var taskId = controller.Plan!.TaskId;
        var window = controller.ControlledWindow!;
        Assert.True(controller.ApprovePlan());
        Assert.Equal(TaskRunState.AwaitingSensitiveConfirmation, controller.State);
        Assert.NotNull(auth.GetTaskAuthorization(taskId));

        controller.Dispose();

        Assert.Null(auth.GetTaskAuthorization(taskId));
        Assert.False(controller.HasTask);
        Assert.False(window.IsAlive);
    }
}

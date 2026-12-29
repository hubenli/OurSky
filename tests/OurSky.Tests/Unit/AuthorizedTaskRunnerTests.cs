// P2-B2 过渡：旧 v1 执行链已标 [Obsolete]，本版本保留（一个版本后随旧链删除代码与测试）。届时移除本抑制。
#pragma warning disable CS0618
using OurSky.Automation.Authorization;
using OurSky.Automation.Execution;
using OurSky.Sessions;
using Xunit;

namespace OurSky.Tests.Unit;

/// <summary>P5 受控测试窗用例。只操作测试进程自己创建的窗口，不触碰用户应用或真实文件。</summary>
public class AuthorizedTaskRunnerTests
{
    private static PlannedAction Step(int i, ActionKind kind, string target, string? payload, string expected, ActionSensitivity s = ActionSensitivity.Ordinary)
        => new(i, kind, s, target, payload, expected);

    private static ActionPlan Plan(params PlannedAction[] steps)
        => new(TaskId.New(), SessionId.New(), "测试计划", "OurSky-Controlled-Test", steps);

    [Fact]
    public void Fingerprint_ChangesWithVersionTargetContentOrSteps()
    {
        var auth = new InMemoryAuthorizationService();
        var p = Plan(Step(1, ActionKind.TypeText, "input", "周五复核", "已填入"));
        var fp = auth.ComputePlanFingerprint(p);
        Assert.NotEqual(fp, auth.ComputePlanFingerprint(p with { PlanVersion = 2 }));
        Assert.NotEqual(fp, auth.ComputePlanFingerprint(p with { TargetApplication = "other" }));
        Assert.NotEqual(fp, auth.ComputePlanFingerprint(p with { Steps = new[] { Step(1, ActionKind.TypeText, "input", "别的内容", "已填入") } }));
        Assert.NotEqual(fp, auth.ComputePlanFingerprint(p with { Steps = new[] { Step(1, ActionKind.Click, "preview", null, "已预览") } }));
    }

    [Fact]
    public void C51_RejectThenApprove_FormFilledAndPreviewed_NotSent()
    {
        using var w = new ControlledTestWindow();
        Assert.True(w.OwnsTarget());
        var runner = new AuthorizedTaskRunner(new InMemoryAuthorizationService(), w);
        runner.Present(Plan(
            Step(1, ActionKind.TypeText, "input", "周五复核", "输入框为周五复核"),
            Step(2, ActionKind.Click, "preview", null, "预览显示周五复核"),
            Step(3, ActionKind.Click, "send", null, "已发送", ActionSensitivity.Sensitive)));

        runner.Reject();
        runner.RunUntilBlocked();
        Assert.Equal(string.Empty, w.InputText);
        Assert.Equal(0, runner.DispatchCount);

        runner.Present(runner.Plan!);
        Assert.True(runner.Approve());
        var state = runner.RunUntilBlocked();
        Assert.Equal(TaskRunState.AwaitingSensitiveConfirmation, state);
        Assert.Equal("周五复核", w.InputText);
        Assert.Equal("预览: 周五复核", w.PreviewText);
        Assert.Equal(0, w.SendCount);
        Assert.Equal(2, runner.DispatchCount);
    }

    [Fact]
    public void C54_Send_VoiceOrRejectDoesNotSend_UiConfirmOnce_DoubleClickNoRepeat_RecipientChangeInvalidates()
    {
        using var w = new ControlledTestWindow();
        var auth = new InMemoryAuthorizationService();
        var runner = new AuthorizedTaskRunner(auth, w) { ObservedContent = () => w.Recipient };
        ActionPlan Make() => Plan(
            Step(1, ActionKind.TypeText, "input", "周五复核", "已填入"),
            Step(2, ActionKind.Click, "send", null, "已发送", ActionSensitivity.Sensitive));

        runner.Present(Make());
        runner.Approve();
        Assert.Equal(TaskRunState.AwaitingSensitiveConfirmation, runner.RunUntilBlocked());

        runner.ConfirmSensitive(ConfirmationChannel.Voice);
        Assert.Equal(0, w.SendCount);

        runner.RejectSensitive();
        Assert.Equal(0, w.SendCount);

        // 重新走一遍并界面确认
        runner.Present(Make());
        runner.Approve();
        runner.RunUntilBlocked();
        runner.ConfirmSensitive(ConfirmationChannel.UiClick);
        Assert.Equal(1, w.SendCount);
        runner.ConfirmSensitive(ConfirmationChannel.UiClick); // 双击
        Assert.Equal(1, w.SendCount);

        // 确认前替换收件人
        runner.Present(Make());
        runner.Approve();
        runner.RunUntilBlocked();
        w.SetRecipient("被替换的收件人");
        runner.ConfirmSensitive(ConfirmationChannel.UiClick);
        Assert.Equal(1, w.SendCount);
        Assert.Equal(TaskRunState.Paused, runner.State);
        Assert.Contains(runner.Records, r => r.Detail.Contains("content_changed"));
    }

    [Fact]
    public void C52_Notes_TwoLines_FindSecondLine_SelectsIt()
    {
        using var w = new ControlledTestWindow();
        var runner = new AuthorizedTaskRunner(new InMemoryAuthorizationService(), w);
        runner.Present(Plan(
            Step(1, ActionKind.TypeText, "notes", "第一行中文\r\n第二行中文", "两行已写入"),
            Step(2, ActionKind.Hotkey, "notes-find", "第二行中文", "选中第二行")));
        runner.Approve();
        Assert.True(TaskRunState.Completed == runner.RunUntilBlocked(), string.Join(" | ", runner.Records) + " notes=[" + w.NotesText + "] sel=[" + w.NotesSelection + "]");
        Assert.Equal("第二行中文", w.NotesSelection);
    }

    [Fact]
    public void C53_FileList_ScrollSelect_MissingAndAmbiguousPause()
    {
        using var w = new ControlledTestWindow();
        var files = Enumerable.Range(1, 40).Select(i => $"样例{i:00}.txt").Concat(new[] { "报告.txt", "报告.txt" }).ToArray();
        w.SetFiles(files);
        var runner = new AuthorizedTaskRunner(new InMemoryAuthorizationService(), w);
        runner.Present(Plan(
            Step(1, ActionKind.Scroll, "files", "10", "滚动到第10项"),
            Step(2, ActionKind.Click, "file:样例12.txt", null, "选中样例12")));
        runner.Approve();
        Assert.Equal(TaskRunState.Completed, runner.RunUntilBlocked());
        Assert.Equal("样例12.txt", w.SelectedFile);
        Assert.Equal(10, w.TopIndex);
        Assert.Equal(files.Length, w.Files.Count);

        runner.Present(Plan(Step(1, ActionKind.Click, "file:不存在.txt", null, "选中")));
        runner.Approve();
        Assert.Equal(TaskRunState.Paused, runner.RunUntilBlocked());
        Assert.Null(w.SelectedFile);

        runner.Present(Plan(Step(1, ActionKind.Click, "file:报告.txt", null, "选中")));
        runner.Approve();
        Assert.Equal(TaskRunState.Paused, runner.RunUntilBlocked());
        Assert.Contains(runner.Records, r => r.Detail == "file_ambiguous");
    }

    [Fact]
    public void C55_Delete_EveryEntryPointNeedsOwnConfirmation_RejectKeepsObject()
    {
        using var w = new ControlledTestWindow();
        w.SetFiles(new[] { "甲.txt", "乙.txt", "丙.txt" });
        var runner = new AuthorizedTaskRunner(new InMemoryAuthorizationService(), w);

        foreach (var entry in new[] { SensitiveEntryPoint.Button, SensitiveEntryPoint.Menu, SensitiveEntryPoint.DeleteKey })
        {
            var target = entry == SensitiveEntryPoint.DeleteKey ? "delete:甲.txt" : entry == SensitiveEntryPoint.Menu ? "delete:乙.txt" : "delete:丙.txt";
            runner.Present(Plan(Step(1, ActionKind.Click, target, null, "已删除", ActionSensitivity.Sensitive)));
            runner.Approve();
            runner.RunUntilBlocked();
            Assert.Equal(TaskRunState.AwaitingSensitiveConfirmation, runner.RequestSensitive(entry));
            Assert.Equal(3, w.Files.Count);
            runner.RejectSensitive();
            Assert.Equal(3, w.Files.Count);
        }

        runner.Present(Plan(Step(1, ActionKind.Click, "delete:甲.txt", null, "已删除", ActionSensitivity.Sensitive)));
        runner.Approve();
        runner.RunUntilBlocked();
        runner.ConfirmSensitive(ConfirmationChannel.UiClick);
        Assert.DoesNotContain("甲.txt", w.Files);

        // 第二个对象：上一次许可不能沿用
        runner.Present(Plan(Step(1, ActionKind.Click, "delete:乙.txt", null, "已删除", ActionSensitivity.Sensitive)));
        runner.RunUntilBlocked();
        Assert.Contains("乙.txt", w.Files);
        runner.Approve();
        runner.RunUntilBlocked();
        Assert.Equal(TaskRunState.AwaitingSensitiveConfirmation, runner.State);
        Assert.Contains("乙.txt", w.Files);
        runner.ConfirmSensitive(ConfirmationChannel.UiClick);
        Assert.DoesNotContain("乙.txt", w.Files);
    }

    [Fact]
    public void C56_BargeInAfterFirstStep_NoNewDispatch_ContentChangeRequiresReauth_CancelDoesNotClaimRollback()
    {
        using var w = new ControlledTestWindow();
        var runner = new AuthorizedTaskRunner(new InMemoryAuthorizationService(), w) { ObservedContent = () => w.NotesText };
        runner.Present(Plan(
            Step(1, ActionKind.TypeText, "notes", "第一步", "已写入"),
            Step(2, ActionKind.TypeText, "notes", "第二步", "已写入"),
            Step(3, ActionKind.TypeText, "notes", "第三步", "已写入")));
        runner.Approve();

        // 只执行第一步：用暂停模拟第一步后插话
        var one = new AuthorizedTaskRunner(new InMemoryAuthorizationService(), w);
        one.Present(Plan(Step(1, ActionKind.TypeText, "notes", "第一步", "已写入")));
        one.Approve();
        one.RunUntilBlocked();
        Assert.Equal("第一步", w.NotesText);

        runner.Present(runner.Plan!);
        runner.Approve();
        runner.Pause("barge_in");
        var dispatched = runner.DispatchCount;
        runner.RunUntilBlocked();
        Assert.Equal(dispatched, runner.DispatchCount);

        // 用户手动改内容
        w.SetNotes("用户改过的内容");
        Assert.False(runner.ResumeByUser());

        runner.Cancel();
        Assert.Equal(TaskRunState.Cancelled, runner.State);
        Assert.Equal("用户改过的内容", w.NotesText); // 取消不回滚
    }

    [Fact]
    public void C57_UnknownResults_AreNotReplayed_AndReportedPartial()
    {
        using var w = new ControlledTestWindow();
        var runner = new AuthorizedTaskRunner(new InMemoryAuthorizationService(), w);
        runner.Present(Plan(
            Step(1, ActionKind.TypeText, "input", "周五复核", "已填入"),
            Step(2, ActionKind.Click, "preview", null, "已预览")));
        runner.Faults[1] = StepFault.CallbackTimeoutAfterTrigger;
        runner.Approve();
        var state = runner.RunUntilBlocked();
        Assert.Equal(TaskRunState.Paused, state);
        Assert.Contains(runner.Records, r => r.Result == StepResultKind.Unknown);
        var d = runner.DispatchCount;
        runner.ResumeByUser();
        runner.RunUntilBlocked();
        Assert.Equal(d + 1, runner.DispatchCount); // 只继续第二步，不重放第一步
        Assert.Equal("预览: 周五复核", w.PreviewText);

        var r2 = new AuthorizedTaskRunner(new InMemoryAuthorizationService(), w);
        r2.Present(Plan(Step(1, ActionKind.TypeText, "input", "部分输入测试", "已填入")));
        r2.Faults[1] = StepFault.PartialInput;
        r2.Approve();
        Assert.Equal(TaskRunState.PartiallyCompleted, r2.RunUntilBlocked());
        Assert.Equal("部分输", w.InputText);

        var r3 = new AuthorizedTaskRunner(new InMemoryAuthorizationService(), w);
        r3.Present(Plan(Step(1, ActionKind.Click, "preview", null, "已预览")));
        r3.Faults[1] = StepFault.TargetUnavailable;
        r3.Approve();
        Assert.Equal(TaskRunState.Paused, r3.RunUntilBlocked());
        Assert.Equal(0, r3.DispatchCount);
    }

    [Fact]
    public void PlanChangedAfterApproval_BlocksExecution()
    {
        using var w = new ControlledTestWindow();
        var runner = new AuthorizedTaskRunner(new InMemoryAuthorizationService(), w);
        var p = Plan(Step(1, ActionKind.TypeText, "input", "原始", "已填入"));
        runner.Present(p);
        runner.Approve();
        runner.ReplacePlan(p with { PlanVersion = 2, Steps = new[] { Step(1, ActionKind.TypeText, "input", "被改", "已填入") } });
        runner.RunUntilBlocked();
        Assert.Equal(0, runner.DispatchCount);
        Assert.NotEqual("被改", w.InputText);
    }

    [Fact]
    public void ExecutionCounter_CountsOnlyActualP5Dispatches_IncludingUnknownNotReplayed()
    {
        using var w = new ControlledTestWindow();
        var counter = new ActionExecutionCounter();
        var runner = new AuthorizedTaskRunner(new InMemoryAuthorizationService(), w, counter);
        runner.Present(Plan(
            Step(1, ActionKind.TypeText, "input", "周五复核", "已填入"),
            Step(2, ActionKind.Click, "preview", null, "已预览")));
        runner.Faults[1] = StepFault.CallbackTimeoutAfterTrigger;

        runner.Approve();
        runner.RunUntilBlocked();
        Assert.Equal(1, runner.DispatchCount);
        Assert.Equal(1, counter.Count);
        Assert.Contains(runner.Records, r => r.Result == StepResultKind.Unknown);

        Assert.True(runner.ResumeByUser());
        runner.RunUntilBlocked();
        Assert.Equal(2, runner.DispatchCount);
        Assert.Equal(2, counter.Count);
        Assert.Equal("预览: 周五复核", w.PreviewText);
    }

    [Fact]
    public void Present_RevokesOldGrant_AndClearsPendingSensitiveEntry()
    {
        using var w = new ControlledTestWindow();
        var auth = new InMemoryAuthorizationService();
        var runner = new AuthorizedTaskRunner(auth, w);
        var plan = Plan(Step(1, ActionKind.Click, "send", null, "已发送", ActionSensitivity.Sensitive));
        runner.Present(plan);
        runner.Approve();
        runner.RunUntilBlocked();
        Assert.Equal(TaskRunState.AwaitingSensitiveConfirmation, runner.State);
        Assert.NotNull(runner.PendingSensitiveStep);
        Assert.NotNull(runner.PendingSensitiveEntry);
        Assert.NotNull(auth.GetTaskAuthorization(plan.TaskId));

        runner.Present(plan);

        Assert.Equal(TaskRunState.AwaitingAuthorization, runner.State);
        Assert.Null(auth.GetTaskAuthorization(plan.TaskId));
        Assert.Null(runner.PendingSensitiveEntry);
        Assert.Null(runner.PendingSensitiveStep);
        Assert.Equal(0, w.SendCount);
        Assert.Equal(TaskRunState.AwaitingAuthorization, runner.ConfirmSensitive(ConfirmationChannel.UiClick));
        Assert.Equal(0, w.SendCount);
    }

    [Fact]
    public void ClosedTarget_ApproveFailsSafely_NoGrantNoThrow()
    {
        using var w = new ControlledTestWindow();
        var auth = new InMemoryAuthorizationService();
        var runner = new AuthorizedTaskRunner(auth, w);
        var plan = Plan(Step(1, ActionKind.TypeText, "input", "不会写入", "已填入"));
        runner.Present(plan);
        w.Dispose();
        Assert.False(w.IsAlive);

        var exception = Record.Exception(() => runner.Approve());

        Assert.Null(exception);
        Assert.False(runner.Approve());
        Assert.Equal(TaskRunState.Paused, runner.State);
        Assert.Null(auth.GetTaskAuthorization(plan.TaskId));
        Assert.Equal(0, runner.DispatchCount);
        Assert.Contains(runner.Records, r => r.Detail == "target_not_controlled_window_at_approval");
        Assert.False(runner.ResumeByUser());
    }

    [Fact]
    public void ClosedTarget_AtSensitiveGate_ConfirmPausesAndRevokes_NoThrow()
    {
        using var w = new ControlledTestWindow();
        var auth = new InMemoryAuthorizationService();
        var runner = new AuthorizedTaskRunner(auth, w) { ObservedContent = () => w.Recipient };
        var plan = Plan(
            Step(1, ActionKind.TypeText, "input", "周五复核", "已填入"),
            Step(2, ActionKind.Click, "send", null, "已发送", ActionSensitivity.Sensitive));
        runner.Present(plan);
        Assert.True(runner.Approve());
        Assert.Equal(TaskRunState.AwaitingSensitiveConfirmation, runner.RunUntilBlocked());
        Assert.Equal(1, runner.DispatchCount);

        w.Dispose();
        Assert.False(w.IsAlive);

        var exception = Record.Exception(() => runner.ConfirmSensitive(ConfirmationChannel.UiClick));

        Assert.Null(exception);
        Assert.Equal(TaskRunState.Paused, runner.State);
        Assert.Null(auth.GetTaskAuthorization(plan.TaskId));
        Assert.Null(runner.PendingSensitiveStep);
        Assert.Equal(1, runner.DispatchCount);
        Assert.Contains(runner.Records, r => r.Detail.Contains("target_unavailable", StringComparison.Ordinal));
        Assert.False(runner.ResumeByUser());
    }

    [Fact]
    public void ReplacePlan_AfterExecutingOldPlan_ResetsProgressAndRunsNewPlanFromFirstStep()
    {
        using var w = new ControlledTestWindow();
        var auth = new InMemoryAuthorizationService();
        var runner = new AuthorizedTaskRunner(auth, w);
        var oldPlan = Plan(Step(1, ActionKind.TypeText, "input", "旧计划内容", "已填入"));
        runner.Present(oldPlan);
        Assert.True(runner.Approve());
        Assert.Equal(TaskRunState.Completed, runner.RunUntilBlocked());
        Assert.Equal("旧计划内容", w.InputText);
        Assert.Equal(new[] { 1 }, runner.CompletedSteps);
        Assert.Equal(1, runner.DispatchCount);

        var newPlan = oldPlan with
        {
            PlanVersion = 2,
            Steps = new[]
            {
                Step(1, ActionKind.TypeText, "input", "新计划内容", "已填入"),
                Step(2, ActionKind.Click, "preview", null, "已预览")
            }
        };
        runner.ReplacePlan(newPlan);

        Assert.Equal(TaskRunState.AwaitingAuthorization, runner.State);
        Assert.Empty(runner.Records);
        Assert.Empty(runner.CompletedSteps);
        Assert.Null(auth.GetTaskAuthorization(newPlan.TaskId));

        Assert.True(runner.Approve());
        Assert.Equal(TaskRunState.Completed, runner.RunUntilBlocked());
        Assert.Equal("新计划内容", w.InputText);
        Assert.Equal("预览: 新计划内容", w.PreviewText);
        Assert.Equal(new[] { 1, 2 }, runner.CompletedSteps);
        Assert.Equal(new[] { 1, 2 }, runner.Records.Select(r => r.StepIndex).ToArray());
        Assert.Equal(3, runner.DispatchCount);
        Assert.Null(auth.GetTaskAuthorization(newPlan.TaskId));
    }

    [Fact]
    public void PartialInput_IsTerminal_RevokesAuthorization_AndCannotBePausedOrResumed()
    {
        using var w = new ControlledTestWindow();
        var auth = new InMemoryAuthorizationService();
        var runner = new AuthorizedTaskRunner(auth, w);
        var plan = Plan(Step(1, ActionKind.TypeText, "input", "部分输入测试", "已填入"));
        runner.Present(plan);
        runner.Faults[1] = StepFault.PartialInput;
        Assert.True(runner.Approve());

        Assert.Equal(TaskRunState.PartiallyCompleted, runner.RunUntilBlocked());
        Assert.Equal("部分输", w.InputText);
        Assert.Equal(1, runner.DispatchCount);
        Assert.Null(auth.GetTaskAuthorization(plan.TaskId));

        runner.Pause("late_pause");
        Assert.Equal(TaskRunState.PartiallyCompleted, runner.State);
        Assert.Equal(TaskRunState.PartiallyCompleted, runner.RequestSensitive(SensitiveEntryPoint.Button));
        Assert.False(runner.ResumeByUser());
        Assert.False(runner.Approve());
        Assert.Equal(TaskRunState.PartiallyCompleted, runner.State);
        Assert.Null(auth.GetTaskAuthorization(plan.TaskId));
        Assert.Equal(1, runner.DispatchCount);
    }
}

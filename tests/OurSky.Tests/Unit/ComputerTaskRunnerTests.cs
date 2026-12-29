// P2-B2 过渡：旧 v1 执行链已标 [Obsolete]，本版本保留（一个版本后随旧链删除代码与测试）。届时移除本抑制。
#pragma warning disable CS0618
using System.Text.Json;
using OurSky.Automation.Execution;
using OurSky.Capture;
using OurSky.Sessions;
using OurSky.Vision.DeepSeek;
using Xunit;

namespace OurSky.Tests.Unit;

public class ComputerTaskRunnerTests
{
    [Fact]
    public void ClarificationRetainsOriginalAndStopsRepeatingQuestions()
    {
        var chat = new OurSky.Vision.RecentConversation();
        Assert.True(chat.Ask("打开文本编辑器中的项目", "用哪个编辑器？"));
        Assert.True(chat.Ask("Visual Studio Code", "要打开哪个项目？"));
        Assert.Equal("打开文本编辑器中的项目", chat.Pending?.Original);
        Assert.Equal("Visual Studio Code", chat.Pending?.Replies[1].Question);
        Assert.False(chat.Ask("本项目", "用哪个编辑器?"));
        Assert.Null(chat.Pending);
    }

    private static readonly ComputerStep Type = new("TypeText","示例","输入框","你好",false,"出现文字");
    private static readonly ComputerStep Send = new("Click","示例","右侧按钮",null,false,"页面变化");
    private static readonly ComputerDecision Ready = new("ready","已核验",null,500,500);

    private sealed class Screen : IScreenCaptureService
    {
        public CaptureFrame Latest = new(1, DateTimeOffset.Now, "v1", new SourceId("display:1"),
            100, 100, CoordinateTransform.Identity, new byte[40000]);
        public bool IsCapturing => true;
        public bool HasValidFrame => true;
        public ObservationSource? ActiveSource => new(Latest.SourceId, ObservationSourceKind.Display, "测试");
        public CaptureStats Stats => new(0, 0, 0, 0, 0);
        public CaptureFailureReason LastFailure => CaptureFailureReason.None;
        public CaptureFrame? TryGetLatestFrame() => Latest;
        public Task StartAsync(ObservationSource source, CancellationToken cancellationToken = default) => Task.CompletedTask;
        public Task StopAsync(CancellationToken cancellationToken = default) => Task.CompletedTask;
        public void InvalidateLatest(CaptureFailureReason reason) { }
        public Task<CaptureFrame?> CaptureOneAsync(ObservationSource source, TimeSpan timeout, CancellationToken cancellationToken = default) => Task.FromResult<CaptureFrame?>(Latest);
        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
        public event EventHandler<CaptureFrame>? FrameArrived { add { } remove { } }
        public event EventHandler<CaptureFailureReason>? CaptureFailed { add { } remove { } }
    }

    private sealed class Loop(params ComputerDecision[] replies) : IComputerDriver, IComputerPlanner
    {
        public Screen Screen = new();
        public List<ComputerStep> Executed = [];
        public List<int> Checks = [];
        public int Confirmations;
        public int ReplanCalls;
        public int ReplanProtocolFailuresRemaining;
        public IReadOnlyList<ComputerStep>? LastCompleted;
        public IReadOnlyList<ComputerStep>? LastRemaining;
        public Func<IReadOnlyList<ComputerStep>, IReadOnlyList<ComputerStep>, ComputerDecision>? OnReplan;
        public MousePriority Mouse = new(TimeProvider.System, () => false);
        public Action<int>? DuringCheck;
        public Action<ComputerStep, bool>? OnPresent;
        public Action<ComputerStep>? OnBind;
        public Task<bool> PresentAsync(ComputerStep step, bool allowLaunch, CancellationToken token)
        {
            OnPresent?.Invoke(step, allowLaunch);
            return Task.FromResult(true);
        }
        public Task<ComputerDecision> PlanAsync(string instruction, CaptureFrame? frame, CancellationToken token) => throw new NotSupportedException();
        public Task<ComputerDecision> CheckAsync(string instruction, ComputerStep[] steps, int next, CaptureFrame frame, CancellationToken token)
        {
            Checks.Add(next);
            DuringCheck?.Invoke(next);
            return Task.FromResult(replies[Checks.Count - 1]);
        }

        public Task<ComputerDecision> ReplanAsync(string instruction, IReadOnlyList<ComputerStep> completed,
            IReadOnlyList<ComputerStep> remaining, CaptureFrame frame, string reason, CancellationToken token)
        {
            ReplanCalls++;
            if (ReplanProtocolFailuresRemaining-- > 0) throw new InvalidOperationException("模型没有返回完整、可核验的动作，已停止。");
            LastCompleted = completed.ToArray();
            LastRemaining = remaining.ToArray();
            return Task.FromResult(OnReplan?.Invoke(completed, remaining)
                ?? new ComputerDecision("blocked", "测试规划器未配置重规划。"));
        }

        public Task<ComputerTarget> BindAsync(ComputerStep step, ComputerDecision position, CaptureFrame frame, CancellationToken token)
        {
            OnBind?.Invoke(step);
            return Task.FromResult(new ComputerTarget(step, null, 50, 50, step == Send ? "发送" : "测试", false));
        }
        public Task DispatchAsync(ComputerTarget target, CancellationToken token)
        {
            Executed.Add(target.Step);
            return Task.CompletedTask;
        }

        public Task<string> Run(ComputerStep[] steps, Action? onConfirm = null, CancellationToken token = default,
            TimeSpan? noProgressLimit = null, Func<DateTimeOffset>? clock = null, Action<ComputerTaskProgress>? progress = null,
            string instruction = "给指定对象发送你好")
            => new ComputerTaskRunner(this, this, Screen, Mouse, noProgressLimit, clock).RunAsync(instruction, steps, Screen.Latest, (_, _) =>
            {
                Confirmations++;
                onConfirm?.Invoke();
                return Task.CompletedTask;
            }, _ => { }, token, progress);
    }

    [Fact]
    public async Task LongTaskExceedsSixteenStepsWithoutHardCap()
    {
        var steps = Enumerable.Range(1, 18)
            .Select(i => new ComputerStep("Click", "画图", $"画布第{i}处", null, false, $"出现第{i}笔"))
            .ToArray();
        var replies = Enumerable.Repeat(Ready, 18).Append(new ComputerDecision("done", "十八个动作全部完成")).ToArray();
        var loop = new Loop(replies);
        var updates = new List<ComputerTaskProgress>();

        Assert.Equal("十八个动作全部完成", await loop.Run(steps, progress: updates.Add, instruction: "在画图里画一幅复杂的图"));

        Assert.Equal(18, loop.Executed.Count);
        Assert.Equal(19, loop.Checks.Count);
        Assert.Equal(0, loop.ReplanCalls);
        Assert.Contains(updates, u => u.CompletedActions == 18 && u.RemainingActions == 0);
    }

    [Fact]
    public async Task BlockedStepInvokesIndependentReplan_OnlyRemainingStepsChange_CompletedNeverReplayed()
    {
        var first = new ComputerStep("Click", "画图", "树干起点", null, false, "出现树干");
        var obsolete = new ComputerStep("Click", "画图", "旧树冠步骤", null, false, "旧结果");
        var branch = new ComputerStep("Click", "画图", "新树冠一", null, false, "树冠一");
        var star = new ComputerStep("Click", "画图", "顶部星星", null, false, "星星出现");
        var loop = new Loop(Ready,
            new ComputerDecision("blocked", "原剩余步骤在当前画布上无法继续"),
            Ready, Ready, new ComputerDecision("done", "圣诞树完成"));
        loop.OnReplan = (completed, remaining) =>
        {
            // 第一次 Ready 只批准绑定/派发；下一步核验说第一笔结果未通过，因此它不能算“已完成成果”。
            Assert.Empty(completed);
            Assert.Equal(new[] { obsolete }, remaining);
            return new ComputerDecision("plan", "依据当前画面改用更短笔画完成整幅树冠和星星", [branch, star]);
        };

        Assert.Equal("圣诞树完成", await loop.Run([first, obsolete], instruction: "画圣诞树"));

        Assert.Equal(1, loop.ReplanCalls);
        Assert.Equal(new[] { first, branch, star }, loop.Executed);
        Assert.Equal(0, loop.Confirmations);
    }

    [Fact]
    public async Task FailedLastDispatchedActionIsNotReportedAsCompleted_WhenReplanning()
    {
        var first = new ComputerStep("Click", "画图", "第一笔", null, false, "第一笔出现");
        var obsolete = new ComputerStep("Click", "画图", "旧第二笔", null, false, "旧第二笔出现");
        var replacement = new ComputerStep("Click", "画图", "替代第二笔", null, false, "替代笔画出现");
        var loop = new Loop(Ready,
            new ComputerDecision("blocked", "上一步第一笔未出现，无法确认"),
            Ready, new ComputerDecision("done", "补救完成"));
        loop.OnReplan = (completed, remaining) =>
        {
            Assert.Empty(completed); // 第一笔已派发但核验失败，不能谎报为已完成成果
            Assert.Equal(new[] { obsolete }, remaining);
            return new ComputerDecision("plan", "基于当前真实画面补救", [replacement]);
        };

        Assert.Equal("补救完成", await loop.Run([first, obsolete], instruction: "画一幅图"));

        Assert.Equal(new[] { first, replacement }, loop.Executed);
        Assert.Equal(new[] { 0, 1, 0, 1 }, loop.Checks);
        Assert.Equal(1, loop.ReplanCalls);
    }

    [Fact]
    public void DragDescriptionInValueIsNormalizedToNullInsteadOfRejectingValidPlan()
    {
        var drag = new ComputerStep("Drag", "画图", "画布树冠区域", "从左上拖到右下", false, "出现三角形");
        var raw = JsonSerializer.Serialize(new ComputerDecision("plan", "画树", [drag]));
        var body = JsonSerializer.Serialize(new { choices = new[] { new { finish_reason = "stop", message = new { content = raw } } } });
        var parsed = DeepSeekComputerPlanner.Parse(body);
        var step = Assert.Single(parsed.Steps!);
        Assert.Equal("Drag", step.Kind);
        Assert.Null(step.Value);
        Assert.Equal("画布树冠区域", step.Target);
    }

    [Fact]
    public async Task FinalVerifiedReadyWithoutNextStep_IsAcceptedAsCompletion()
    {
        var first = new ComputerStep("Click", "任意应用", "普通目标", null, false, "目标完成");
        var loop = new Loop(Ready, new ComputerDecision("ready", "最后一步已核验，全部目标完成"));
        Assert.Equal("最后一步已核验，全部目标完成", await loop.Run([first], instruction: "完成一个通用任务"));
        Assert.Equal(new[] { first }, loop.Executed);
        Assert.Equal(new[] { 0, 1 }, loop.Checks);
    }

    [Fact]
    public async Task MalformedReplanIsRetriedWithFeedback_InsteadOfCrashingLongTask()
    {
        var first = new ComputerStep("Click", "画图", "第一笔", null, false, "出现第一笔");
        var old = new ComputerStep("Click", "画图", "旧步骤", null, false, "旧结果");
        var replacement = new ComputerStep("Click", "画图", "新步骤", null, false, "新结果");
        var loop = new Loop(Ready, new ComputerDecision("blocked", "原策略无效"), Ready, new ComputerDecision("done", "恢复并完成"));
        loop.ReplanProtocolFailuresRemaining = 1;
        loop.OnReplan = (_, _) => new ComputerDecision("plan", "符合协议的替代步骤", [replacement]);

        Assert.Equal("恢复并完成", await loop.Run([first, old], instruction: "完成通用任务"));

        Assert.Equal(2, loop.ReplanCalls);
        Assert.Equal(new[] { first, replacement }, loop.Executed);
    }

    [Fact]
    public async Task ReplanCannotChangeFrozenApplicationOrIntroduceSensitiveTargets()
    {
        var first = new ComputerStep("Click", "画图", "树干", null, false, "出现树干");
        var rest = new ComputerStep("Click", "画图", "树冠", null, false, "出现树冠");
        var loop = new Loop(Ready, new ComputerDecision("blocked", "需要调整"));
        loop.OnReplan = (_, _) => new ComputerDecision("plan", "换到另一个应用", [new ComputerStep("Click", "记事本", "发送按钮", null, true, "发送内容")]);

        var error = await Assert.ThrowsAsync<InvalidOperationException>(() => loop.Run([first, rest], instruction: "画圣诞树"));

        Assert.Contains("已停止", error.Message);
        Assert.Equal(new[] { first }, loop.Executed); // 重规划被本地拒绝，未执行越界新步骤，也未重放第一步
        Assert.Equal(1, loop.ReplanCalls);
    }

    [Fact]
    public async Task NoProgressFuseStopsStalledRecovery_ButHasNoTotalActionCap()
    {
        var now = new DateTimeOffset(2026, 12, 25, 12, 0, 0, TimeSpan.Zero);
        var first = new ComputerStep("Click", "画图", "第一笔", null, false, "出现第一笔");
        var second = new ComputerStep("Click", "画图", "第二笔", null, false, "出现第二笔");
        var third = new ComputerStep("Click", "画图", "替代第三笔", null, false, "出现替代笔画");
        var loop = new Loop(Ready, new ComputerDecision("blocked", "原剩余步骤无法继续"));
        loop.DuringCheck = index =>
        {
            if (loop.Checks.Count == 2) now = now.AddSeconds(11);
        };
        loop.OnReplan = (_, _) => new ComputerDecision("plan", "改用替代步骤", [third]);

        var error = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            loop.Run([first, second], noProgressLimit: TimeSpan.FromSeconds(10), clock: () => now));

        Assert.Contains("无进展熔断", error.Message);
        Assert.Equal(new[] { first }, loop.Executed);
        Assert.Equal(1, loop.ReplanCalls); // 重规划本身不算已验证进展，不能把 10 秒停滞时钟清零
        Assert.Equal(2, loop.Checks.Count);
    }

    [Fact]
    public async Task MouseDuringVerification_DiscardsOldCoordinatesWithoutReplayingCompletedStep()
    {
        var loop = new Loop(Ready, Ready, Ready, new("done","已完成"));
        loop.DuringCheck = i =>
        {
            if (i == 1 && loop.Checks.Count == 2) loop.Mouse.Notify();
        };
        Assert.Equal("已完成", await loop.Run([Type,Send]));
        Assert.Equal(new[] { 0, 1, 1, 2 },loop.Checks);
        Assert.Equal(new[] { Type,Send },loop.Executed);
        Assert.Equal(1, loop.Confirmations);
    }

    [Fact]
    public async Task HeldButtonPreventsResume_EscapeCancelsWait()
    {
        var gate = new MousePriority(TimeProvider.System, () => true);
        gate.Notify();
        using var cts = new CancellationTokenSource();
        var waiting = gate.WaitAsync(cts.Token);
        await Task.Delay(1650);
        Assert.True(gate.Paused);
        Assert.False(waiting.IsCompleted);
        cts.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => waiting);
    }

    [Fact]
    public async Task ChecksBeforeEachActionAndAfterLast_ActualButtonUpgradesRisk()
    {
        var loop = new Loop(Ready, Ready, new("done", "消息已显示"));
        Assert.Equal("消息已显示", await loop.Run([Type,Send]));
        Assert.Equal(new[] { Type, Send }, loop.Executed);
        Assert.Equal(new[] { 0, 1, 2 }, loop.Checks);
        Assert.Equal(1, loop.Confirmations);
    }

    [Fact]
    public async Task ChangedScreenAfterConfirmationDoesNotClick()
    {
        var loop = new Loop(Ready, new("blocked", "新画面无法确认目标"));
        await Assert.ThrowsAsync<InvalidOperationException>(() => loop.Run([Send], () =>
        {
            loop.Screen.Latest = loop.Screen.Latest with { FrameId = 2, BgraPixels = Enumerable.Repeat((byte)10,40000).ToArray() };
        }));
        Assert.Empty(loop.Executed);
    }

    [Fact]
    public async Task MismatchedPointBringsBackTargetAndRetriesOnlyUnsentStep()
    {
        var loop = new Loop(Ready, Ready, Ready, new("done", "已提交"));
        var bounced = false;
        loop.OnBind = step =>
        {
            if (step == Send && !bounced) throw new TargetRecheckException("坐标落在其他窗口。", obscured: true);
        };
        loop.OnPresent = (step, launch) =>
        {
            Assert.Equal(Send, step);
            Assert.False(launch);
            bounced = true;
            loop.Screen.Latest = loop.Screen.Latest with { FrameId = 2 };
        };
        Assert.Equal("已提交", await loop.Run([Type, Send]));
        Assert.True(bounced);
        Assert.Equal(new[] { 0, 1, 1, 2 }, loop.Checks);
        Assert.Equal(new[] { Type, Send }, loop.Executed);
        Assert.Equal(1, loop.Confirmations);
    }

    [Fact]
    public async Task SystemLaunchDoesNotRequireAVisibleTargetBeforeOpening()
    {
        var search = new ComputerStep("SearchWeb", "默认浏览器", "项目资料", "Windows 快捷键", false, "看到搜索结果");
        var loop = new Loop(new ComputerDecision("done", "搜索结果已打开"));
        Assert.Equal("搜索结果已打开", await loop.Run([search]));
        Assert.Equal(new[] { 1 }, loop.Checks);
        Assert.Equal(search, Assert.Single(loop.Executed));
    }

    [Fact]
    public async Task UserTakeoverDuringSensitiveConfirmationCancelsRemainingWork()
    {
        using var cts = new CancellationTokenSource();
        var loop = new Loop(Ready);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => loop.Run([Send],cts.Cancel,cts.Token));
        Assert.Empty(loop.Executed);
    }

    [Fact]
    public async Task CannotChangePlanOrReplayAfterUnverifiedResult()
    {
        var loop = new Loop(Ready, new("blocked", "无法核验"));
        await Assert.ThrowsAsync<InvalidOperationException>(() => loop.Run([Type, Send]));
        Assert.Equal(Type, Assert.Single(loop.Executed));
        var replaced = new Loop(Ready with { Steps = [Send] });
        await Assert.ThrowsAsync<InvalidOperationException>(() => replaced.Run([Type]));
        Assert.Empty(replaced.Executed);
    }

    [Theory]
    [InlineData("Enter")]
    [InlineData("Ctrl+Enter")]
    [InlineData("Shift+Delete")]
    [InlineData("Ctrl+V")]
    [InlineData("Alt+F4")]
    public void LocalRiskOverridesModel(string chord)
    {
        var step = Type with { Kind="Hotkey",Value=chord };
        ComputerPolicy.Validate([step]);
        Assert.True(ComputerPolicy.NeedsConfirmation(step,"编辑区"));
    }

    [Theory]
    [InlineData("OpenUrl","file:///D:/test")]
    [InlineData("OpenUrl","javascript:alert(0)")]
    [InlineData("TypeText","正文\n下一行")]
    [InlineData("Hotkey","Win+R")]
    [InlineData("Hotkey","Ctrl+Alt+Delete")]
    [InlineData("Scroll","-999")]
    [InlineData("Shell","dir")]
    public void RefusesUnsupportedOrAmbiguousData(string kind,string value)
        => Assert.Throws<InvalidOperationException>(() => ComputerPolicy.Validate([Type with { Kind=kind, Value=value }]));

    [Fact]
    public void OrdinaryUnnamedPointClick_NoLongerTriggersConfirmation_ButConfirmButtonDoes()
    {
        var ordinaryCanvasClick = new ComputerStep("Click", "画图", "工具栏中的蓝色形状", null, false, "画布出现蓝色形状");
        Assert.False(ComputerPolicy.NeedsConfirmation(ordinaryCanvasClick, ""));

        var quizOptionClick = new ComputerStep("Click", "Microsoft Edge", "「print」", null, false, "选项被选中");
        Assert.False(ComputerPolicy.NeedsConfirmation(quizOptionClick, ""));

        var confirmButton = new ComputerStep("Click", "聊天窗口", "确认发送按钮", null, false, "消息发送给当前收件人");
        Assert.True(ComputerPolicy.NeedsConfirmation(confirmButton, "确认"));

        var observeExpected = new ComputerStep("Click", "Microsoft Edge", "「下一题」", null, false, "确认页面显示下一题");
        Assert.False(ComputerPolicy.NeedsConfirmation(observeExpected, "下一题"));

        var quizAdvance = new ComputerStep("Click", "Microsoft Edge", "「下一题」", null, false, "提交本题答案并进入下一题，仅操作这一题");
        Assert.False(ComputerPolicy.NeedsConfirmation(quizAdvance, "下一题 "));
    }

    [Theory]
    [InlineData("新建标签页", "Ctrl+N", "出现空白页，不覆盖旧文档", false)]
    [InlineData("窗口", "Ctrl+N", "不会发送任何内容", false)]
    [InlineData("发送按钮", "发送", "消息已发送", true)]
    [InlineData("删除按钮", "删除", "文件被移除", true)]
    [InlineData("发送按钮", "发送", "未发送，仅停留", true)]
    public void NegativeExpectedTextDoesNotCreateFalseCriticalAlert(string target, string control, string expected, bool required)
    {
        var step = Type with { Kind = "Click", Target = target, Sensitive = false, Expected = expected };
        Assert.Equal(required, ComputerPolicy.NeedsConfirmation(step, control));
    }

    [Fact]
    public void PlanProtocolRequiresCompleteAndExplicitRisk()
    {
        static string Wrap(ComputerDecision decision, string finish = "stop") =>
            JsonSerializer.Serialize(new { choices = new[] { new {finish_reason=finish, message=new {content=JsonSerializer.Serialize(decision)}}}});
        var plan = new ComputerDecision("plan","预览",[Type]);
        Assert.Equal(Type, Assert.Single(DeepSeekComputerPlanner.Parse(Wrap(plan)).Steps!));
        Assert.Equal("replan", DeepSeekComputerPlanner.Parse(Wrap(new ComputerDecision("replan", "当前画法需要换一种策略"))).Status);
        Assert.Throws<InvalidOperationException>(() => DeepSeekComputerPlanner.Parse(Wrap(plan,"length")));
        Assert.Throws<InvalidOperationException>(() => DeepSeekComputerPlanner.Parse(Wrap(plan with {Steps=[Type with {Sensitive=null}]})));
        Assert.Throws<InvalidOperationException>(() => DeepSeekComputerPlanner.Parse(Wrap(plan with {Status="ready"})));
    }

    [Fact]
    public void PassiveFillerClickIsTrimmed_ButRealStepsAndUnsafeClicksArePreserved()
    {
        var type = Type with { Sensitive = false };
        var filler = new ComputerStep("Click", "记事本", "窗口标题栏的空白处", null, false, "焦点回到记事本窗口，不执行保存或关闭");
        var steps = ComputerPolicy.TrimTrailingPassiveSteps([type, filler]);
        Assert.Equal(new[] { type }, steps);

        // 即使模型保守地把“点标题栏停住”标为 sensitive=true，它仍是纯装饰性空操作，不应让用户多确认一次。
        var overFlaggedFiller = filler with { Sensitive = true };
        Assert.Equal(new[] { type }, ComputerPolicy.TrimTrailingPassiveSteps([type, overFlaggedFiller]));

        var realClick = new ComputerStep("Click", "记事本", "菜单栏的保存按钮", null, false, "打开保存对话框");
        Assert.Equal(new[] { type, realClick }, ComputerPolicy.TrimTrailingPassiveSteps([type, realClick]));

        var riskyClick = new ComputerStep("Click", "聊天窗口", "发送按钮", null, true, "消息发送到对方");
        Assert.Equal(new[] { type, riskyClick }, ComputerPolicy.TrimTrailingPassiveSteps([type, riskyClick]));

        var browserObservationFiller = new ComputerStep("Click", "Microsoft Edge", "页面成功提示", null, false,
            "确认页面显示成功提示，随后停在当前页面。");
        Assert.Equal(new[] { type }, ComputerPolicy.TrimTrailingPassiveSteps([type, browserObservationFiller]));

        var calculatorObservationFiller = new ComputerStep("Click", "计算器", "显示区结果", null, false,
            "读取并核对 12+34 的结果，随后告知用户。");
        Assert.Equal(new[] { type }, ComputerPolicy.TrimTrailingPassiveSteps([type, calculatorObservationFiller]));

        var realLink = new ComputerStep("Click", "Microsoft Edge", "搜索结果", null, false, "打开搜索结果页面");
        Assert.Equal(new[] { type, realLink }, ComputerPolicy.TrimTrailingPassiveSteps([type, realLink]));

        var wrappedPlan = new ComputerDecision("plan", "测试", [type, filler, browserObservationFiller]);
        static string Wrap(ComputerDecision d) => JsonSerializer.Serialize(new { choices = new[] { new {finish_reason="stop", message=new {content=JsonSerializer.Serialize(d)}}}});
        Assert.Equal(new[] { type }, DeepSeekComputerPlanner.Parse(Wrap(wrappedPlan)).Steps!);
    }

    [Fact]
    public async Task LaunchForegroundConfirmationRetriesUntilTargetReallyBecomesForeground()
    {
        var hwnd = new IntPtr(42);
        var foreground = new IntPtr(7);
        var activations = 0;
        var retrier = new WindowFocusRetrier(
            () => foreground,
            target =>
            {
                Assert.Equal(hwnd, target);
                activations++;
                // 第一次激活像旧实现一样尚未真正生效；第二次才切到目标。
                if (activations >= 2) foreground = hwnd;
                return foreground == hwnd;
            },
            (_, _) => Task.CompletedTask);

        Assert.True(await retrier.EnsureForegroundAsync(hwnd, default));
        Assert.Equal(2, activations);
        Assert.Equal(hwnd, foreground);
    }

    [Fact]
    public void BrowserInteractionUsesVisibleEdge_WhenOurSkyIsForegroundAndModelClaimsChrome()
    {
        var modelStep = new ComputerStep("Click", "Google Chrome", "选项「C print」", null, false, "选项被选中");
        var normalized = DeepSeekComputerPlanner.NormalizeForegroundBrowser(
            modelStep,
            @"C:\agent\oursky\src\bin\Debug\net10.0-windows10.0.19041.0\OurSky.exe",
            [@"C:\Program Files (x86)\Microsoft\Edge\Application\msedge.exe"],
            "在微软浏览器里面做这道题，不要打开谷歌");

        Assert.Equal("Microsoft Edge", normalized.App);
        Assert.Equal(modelStep.Target, normalized.Target);
    }

    [Fact]
    public async Task OccludedPaintWindow_IsRefocusedAndRetried_WithoutReplayingAnyAction()
    {
        var draw = new ComputerStep("Click", "画图", "画布", null, false, "画布出现颜色");
        var loop = new Loop(
            new ComputerDecision("blocked", "画图窗口被其他窗口遮挡，画布被隔开，无法操作。"),
            Ready,
            new("done", "画布已出现所需内容"));
        var presented = new List<(ComputerStep Step, bool AllowLaunch)>();
        loop.OnPresent = (step, launch) => presented.Add((step, launch));

        Assert.Equal("画布已出现所需内容", await loop.Run([draw]));

        Assert.Equal((draw, false), Assert.Single(presented));
        Assert.Equal(new[] { draw }, loop.Executed);
        Assert.Equal(new[] { 0, 0, 1 }, loop.Checks);
    }

    [Theory]
    [InlineData("在微软浏览器里面做这道题，只做这一题，不要打开谷歌浏览器", false)]
    [InlineData("打开画图画一条线，不要保存到文件", false)]
    [InlineData("打开记事本输入你好，别用浏览器", false)]
    [InlineData("只讲解这道题，不要执行任何操作", true)]
    [InlineData("只指出发送按钮在哪，别点击", true)]
    [InlineData("请给出操作步骤，先不要动手", true)]
    public void ActionRequestWithNegatedWrongAppIsNotEmptyReadOnly(string instruction, bool expected)
        => Assert.Equal(expected, ComputerPolicy.ReadOnly(instruction));

    [Theory]
    [InlineData("画布中覆盖整条残留斜线的矩形区域", false)]
    [InlineData("画布内已选中的残留斜线区域", false)]
    [InlineData("「覆盖保存」按钮", true)]
    [InlineData("覆盖保存", true)]
    public void OnlyControlLabelsNotNaturalRegionDescriptionsTriggerRiskWords(string target, bool expected)
    {
        var step = new ComputerStep("Click", "任意应用", target, null, false, "区域被选中或操作执行");
        Assert.Equal(expected, ComputerPolicy.NeedsConfirmation(step, ""));
    }

    [Fact]
    public void GenericOrthographicControlVariantRequiresUniqueMatch()
    {
        Assert.Equal("撤消", AccessibilityObservation.UniqueOrthographicVariant("撤销", ["撤消", "重做", "保存"]));
        Assert.Null(AccessibilityObservation.UniqueOrthographicVariant("直线", ["曲线", "直线", "虚线"]));
        Assert.Null(AccessibilityObservation.UniqueOrthographicVariant("撤销", ["撤消", "撤梢"]));
        Assert.Null(AccessibilityObservation.UniqueOrthographicVariant("画布中的撤销区域", ["撤销"]));
    }

    [Fact]
    public void DragActionIsAcceptedByGenericPolicy()
    {
        var drag = new ComputerStep("Drag", "画图", "画布", null, false, "画布出现一条线");
        Assert.Null(Record.Exception(() => ComputerPolicy.Validate([drag])));
    }

    [Fact]
    public void LaunchStepWithOmittedTargetGetsSafeDisplayLabel_ButClickStillRequiresTarget()
    {
        static string Wrap(ComputerDecision d) => JsonSerializer.Serialize(new { choices = new[] { new {finish_reason="stop", message=new {content=JsonSerializer.Serialize(d)}}}});
        var openUrl = new ComputerStep("OpenUrl", "Microsoft Edge", null!, "https://example.com/", false, "打开页面");
        var parsed = DeepSeekComputerPlanner.Parse(Wrap(new ComputerDecision("plan", "打开网页", [openUrl])));
        Assert.Equal("https://example.com/", Assert.Single(parsed.Steps!).Target);

        var clickWithoutTarget = new ComputerStep("Click", "Microsoft Edge", "", null, false, "点击");
        Assert.Throws<InvalidOperationException>(() =>
            DeepSeekComputerPlanner.Parse(Wrap(new ComputerDecision("plan", "点击", [clickWithoutTarget]))));
    }

    [Fact]
    public void CheckRequestExplicitlySeparatesLastDispatchedFromNextStep()
    {
        var steps = new[] { Type, Send };
        using var first = JsonDocument.Parse(DeepSeekComputerPlanner.BuildCheckRequest("指令", steps, 0, "App.exe", "标题", 3840, 2160));
        Assert.Equal(0, first.RootElement.GetProperty("completedCount").GetInt32());
        Assert.Equal(JsonValueKind.Null, first.RootElement.GetProperty("lastDispatched").ValueKind);
        Assert.Equal("输入框", first.RootElement.GetProperty("nextStep").GetProperty("target").GetString());
        Assert.Equal("App.exe", first.RootElement.GetProperty("foreground").GetProperty("executable").GetString());

        using var second = JsonDocument.Parse(DeepSeekComputerPlanner.BuildCheckRequest("指令", steps, 1, null, null, 3840, 2160));
        Assert.Equal(1, second.RootElement.GetProperty("completedCount").GetInt32());
        Assert.Equal("输入框", second.RootElement.GetProperty("lastDispatched").GetProperty("target").GetString());
        Assert.Equal("出现文字", second.RootElement.GetProperty("lastDispatched").GetProperty("expected").GetString());
        Assert.Equal("右侧按钮", second.RootElement.GetProperty("nextStep").GetProperty("target").GetString());
        Assert.Equal("页面变化", second.RootElement.GetProperty("nextStep").GetProperty("expected").GetString());
    }

    [Fact]
    public void CheckRequestCarriesObservedAccessibleControlsForGenericReasoning()
    {
        var observed = new AccessibleControl[]
        {
            new("示例绘图工具", "Button", ["invoke", "toggle"], 120, 240)
        };
        using var doc = JsonDocument.Parse(DeepSeekComputerPlanner.BuildCheckRequest(
            "画图", [Type], 1, null, null, 3840, 2160, observed));
        var controls = doc.RootElement.GetProperty("uiControls");
        var control = Assert.Single(controls.EnumerateArray());
        Assert.Equal("示例绘图工具", control.GetProperty("name").GetString());
        Assert.Equal("Button", control.GetProperty("role").GetString());
        Assert.Contains("toggle", control.GetProperty("actions").EnumerateArray().Select(x => x.GetString()));
        Assert.Equal(120, control.GetProperty("x").GetInt32());
        Assert.Equal(240, control.GetProperty("y").GetInt32());
    }

    [Theory]
    [InlineData("三角形轮廓内部中心")]
    [InlineData("工具栏中的矩形区域")]
    [InlineData("画布上方的绿色形状")]
    public void NaturalCanvasDescriptionsDoNotBecomeAccessibleControlNames(string description)
    {
        var names = WindowsComputerDriver.InvokableNames(description);
        Assert.DoesNotContain("三角形", names);
        Assert.DoesNotContain("矩形", names);
        Assert.DoesNotContain("绿色", names);
    }

}

namespace OurSky.Automation.Execution;

using OurSky.Automation.Authorization;
using OurSky.Sessions;

/// <summary>等待用户亲自点击确认时，界面需要展示的对象、内容和后果。</summary>
[Obsolete("P2-B2：旧 v1 执行链已冻结，仅受控演示/回退（OURSKY_AGENT_ENGINE=v1）使用；一个版本后删除。新代码请用 v2 工具引擎（AgentLoop/ToolScheduler）。")]
public sealed record SensitivePrompt(
    int StepIndex,
    SensitiveEntryPoint EntryPoint,
    string ObjectSummary,
    string ContentSummary,
    string ConsequenceSummary);

/// <summary>
/// 主窗口的 P5 授权入口。当前只管理本进程创建的 <see cref="ControlledTestWindow"/>，
/// 不触碰浏览器、记事本、文件资源管理器或真实文件。
/// 计划由本地固定生成，用于在无外部副作用的前提下走通授权界面；
/// 模拟视觉返回的候选计划仍只进入 P3 只读预览，不会自动交给执行器。
/// </summary>
[Obsolete("P2-B2：旧 v1 执行链已冻结，仅受控演示/回退（OURSKY_AGENT_ENGINE=v1）使用；一个版本后删除。新代码请用 v2 工具引擎（AgentLoop/ToolScheduler）。")]
public sealed class TaskAuthorizationController : IDisposable
{
    private readonly InMemoryAuthorizationService _auth;
    private readonly ActionExecutionCounter _executionCounter;
    private ControlledTestWindow? _window;
    private AuthorizedTaskRunner? _runner;
    private string _pauseReason = string.Empty;
    private bool _disposed;

    public TaskAuthorizationController(
        InMemoryAuthorizationService auth,
        ActionExecutionCounter executionCounter)
    {
        _auth = auth;
        _executionCounter = executionCounter;
    }

    public event EventHandler? Changed;

    public bool HasTask => _runner is not null;
    public TaskRunState? State => _runner?.State;
    public ActionPlan? Plan => _runner?.Plan;
    public long DispatchCount => _runner?.DispatchCount ?? 0;
    public long ExecutionCount => _executionCounter.Count;

    /// <summary>暂停态下是否仍满足原授权与目标内容基线；不可恢复时界面禁用「继续」。</summary>
    public bool CanResume => _runner?.State == TaskRunState.Paused && _runner.CanResumeByUser();

    /// <summary>受控目标仍存活且确认卡对应的步骤可被派发时，确认按钮才可启用。</summary>
    public bool CanConfirmSensitive => _runner?.PendingSensitiveStep is not null && IsTargetOperational;
    public IReadOnlyList<StepRecord> Records => _runner?.Records ?? Array.Empty<StepRecord>();
    public string Feedback { get; private set; } = "尚未载入受控计划。请点击「受控演示」打开仅用于测试的演示窗。";

    /// <summary>当前待确认的敏感步骤。只有 Runner 真正停在等待确认状态时才非空。</summary>
    public SensitivePrompt? PendingSensitive
    {
        get
        {
            var runner = _runner;
            var step = runner?.PendingSensitiveStep;
            if (runner is null || step is null) return null;

            var target = step.TargetDescription;
            var window = _window;
            var targetReadable = false;
            string? recipient = null;
            string? input = null;
            if (window is not null && window.IsAlive)
            {
                try
                {
                    recipient = window.Recipient;
                    input = window.InputText;
                    targetReadable = true;
                }
                catch
                {
                    targetReadable = false;
                }
            }

            string objectSummary;
            string contentSummary;
            if (!targetReadable)
            {
                objectSummary = "受控测试窗已关闭或不可用，无法读取当前对象";
                contentSummary = "无法读取当前收件人或输入内容；该步骤不能确认，不会派发";
            }
            else if (target == "send")
            {
                objectSummary = $"受控测试窗的「发送」按钮；当前收件人：{recipient}";
                contentSummary = $"输入框当前内容：「{input}」";
            }
            else if (target.StartsWith("delete:", StringComparison.Ordinal))
            {
                objectSummary = $"受控测试窗内存文件列表中的「{target[7..]}」";
                contentSummary = "仅从内存列表移除该项，不删除任何真实文件";
            }
            else if (step.Kind == ActionKind.TypeText)
            {
                objectSummary = $"受控测试窗目标「{target}」";
                contentSummary = $"写入内容：「{step.InputPayload ?? string.Empty}」";
            }
            else
            {
                objectSummary = $"受控测试窗目标「{target}」";
                contentSummary = step.InputPayload is null ? "（无附加输入）" : $"参数：「{step.InputPayload}」";
            }

            return new SensitivePrompt(
                step.StepIndex,
                runner.PendingSensitiveEntry ?? SensitiveEntryPoint.Button,
                objectSummary,
                contentSummary,
                step.ExpectedResult);
        }
    }

    /// <summary>打开新的受控演示窗并载入固定的本地演示计划。此时尚未授权，不派发任何动作。</summary>
    public bool StartControlledDemo(SessionId? sessionId = null)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);

        var previous = _runner;
        if (previous is not null && !CancelTask("replaced_by_controlled_demo"))
        {
            // 终态任务（如 PartiallyCompleted）不再可取消，但必须确保旧授权不留存。
            if (previous.Plan is not null) _auth.RevokeTaskAuthorization(previous.Plan.TaskId);
        }
        _window?.Dispose();
        _window = null;
        _runner = null;

        ControlledTestWindow newWindow;
        try
        {
            newWindow = new ControlledTestWindow();
        }
        catch (Exception ex)
        {
            Feedback = $"受控测试窗启动失败：{ex.Message}";
            NotifyChanged();
            throw;
        }

        _window = newWindow;
        var runner = new AuthorizedTaskRunner(_auth, newWindow, _executionCounter)
        {
            // 收件人、已填内容和预览都是确认依据。每步经核验后执行器会推进基线；
            // 批准后若这些内容再被改动，原授权不得继续使用。窗口关闭时返回哨兵值，绝不读取已销毁控件。
            ObservedContent = () => newWindow.IsAlive
                ? string.Join('\u001F', newWindow.Recipient, newWindow.InputText, newWindow.PreviewText)
                : "\u0000target_unavailable"
        };
        runner.Present(CreateControlledDemoPlan(sessionId ?? SessionId.New()));
        _runner = runner;
        _pauseReason = string.Empty;
        SetFeedbackForState();
        NotifyChanged();
        return true;
    }

    /// <summary>可执行的本地演示计划。步骤目标只对应受控测试窗已有的控件。</summary>
    public static ActionPlan CreateControlledDemoPlan(SessionId sessionId)
        => new(
            TaskId.New(),
            sessionId,
            "受控复核演示：填写复核意见，预览后经单独确认发送",
            ControlledTestWindow.TitlePrefix,
            new[]
            {
                new PlannedAction(
                    1,
                    ActionKind.TypeText,
                    ActionSensitivity.Ordinary,
                    "input",
                    "周五复核",
                    "受控测试窗输入框显示「周五复核」"),
                new PlannedAction(
                    2,
                    ActionKind.Click,
                    ActionSensitivity.Ordinary,
                    "preview",
                    null,
                    "预览区显示「预览: 周五复核」，发送计数不变"),
                new PlannedAction(
                    3,
                    ActionKind.Click,
                    ActionSensitivity.Sensitive,
                    "send",
                    null,
                    "向当前收件人发送一次；发送计数 +1，仅发生在受控测试窗内存中")
            });

    /// <summary>用户点击「批准并执行」。只执行普通步骤，遇到敏感步骤必须停下等待单独确认。</summary>
    public bool ApprovePlan()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        var runner = _runner;
        if (runner?.Plan is null || runner.State != TaskRunState.AwaitingAuthorization) return false;
        if (!runner.Approve())
        {
            _pauseReason = string.Empty;
            SetFeedbackForState();
            NotifyChanged();
            return false;
        }

        _pauseReason = string.Empty;
        if (runner.State == TaskRunState.Running) runner.RunUntilBlocked();
        SetFeedbackForState();
        NotifyChanged();
        return true;
    }

    /// <summary>用户在计划授权前点击「拒绝」。不派发任何步骤。</summary>
    public bool RejectPlan()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        var runner = _runner;
        if (runner?.Plan is null || runner.State != TaskRunState.AwaitingAuthorization) return false;
        runner.Reject();
        _pauseReason = "plan_rejected";
        SetFeedbackForState();
        NotifyChanged();
        return true;
    }

    /// <summary>用户点击「暂停」或收到本地插话通知。只暂停已获授权的任务。</summary>
    public bool Pause(string reason = "user_pause")
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        var runner = _runner;
        if (runner is null || runner.State is not (TaskRunState.Running or TaskRunState.AwaitingSensitiveConfirmation))
        {
            return false;
        }

        var targetWasAvailable = runner.TargetAvailable;
        runner.Pause(reason);
        _pauseReason = reason;
        SetFeedbackForState();
        NotifyChanged();
        // 目标已关闭时 Runner 转入不可恢复暂停并撤权；返回 false 避免调用方误报“已按插话/暂停正常停住”。
        return targetWasAvailable && runner.TargetAvailable;
    }

    /// <summary>用户点击「继续」。计划或目标内容已变更时拒绝继续，不自动重新授权。</summary>
    public bool ResumeByUser()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        var runner = _runner;
        if (runner is null || runner.State != TaskRunState.Paused) return false;
        if (!runner.ResumeByUser())
        {
            Feedback = !runner.TargetAvailable
                ? "不能继续：受控演示窗已关闭或不可用，原授权已撤销，未派发后续步骤。请取消本任务并重新载入受控演示。"
                : "不能继续：计划或目标内容已变化，原授权已失效。未派发后续步骤；请取消本任务，重新载入受控演示并授权。";
            NotifyChanged();
            return false;
        }

        _pauseReason = string.Empty;
        if (runner.State == TaskRunState.Running) runner.RunUntilBlocked();
        SetFeedbackForState();
        NotifyChanged();
        return true;
    }

    /// <summary>仅由确认按钮的 Click 事件调用，渠道固定为 UiClick。</summary>
    public bool ConfirmSensitiveByUiClick()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        var runner = _runner;
        if (runner?.Plan is null || runner.State != TaskRunState.AwaitingSensitiveConfirmation) return false;

        runner.ConfirmSensitive(ConfirmationChannel.UiClick);
        _pauseReason = string.Empty;
        SetFeedbackForState();
        NotifyChanged();
        return true;
    }

    /// <summary>拒绝当前敏感步骤，不派发该步骤；之前的已完成内容保留。</summary>
    public bool RejectSensitive()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        var runner = _runner;
        if (runner?.Plan is null || runner.State != TaskRunState.AwaitingSensitiveConfirmation) return false;

        runner.RejectSensitive();
        _pauseReason = "sensitive_rejected";
        SetFeedbackForState();
        NotifyChanged();
        return true;
    }

    /// <summary>取消未完成任务并撤销授权。已提交的输入或发送不会回滚。</summary>
    public bool CancelTask(string reason = "user_cancel")
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        var runner = _runner;
        if (runner?.Plan is null) return false;
        if (runner.State is TaskRunState.Completed
            or TaskRunState.Rejected
            or TaskRunState.Cancelled
            or TaskRunState.PartiallyCompleted
            or TaskRunState.Unknown)
        {
            return false;
        }

        runner.Cancel();
        _pauseReason = reason;
        SetFeedbackForState();
        NotifyChanged();
        return true;
    }

    /// <summary>仅测试用：查看控制器实际操作的受控窗口与执行器，不向外暴露到界面层。</summary>
    internal ControlledTestWindow? ControlledWindow => _window;
    internal AuthorizedTaskRunner? Runner => _runner;

    private void SetFeedbackForState()
    {
        var runner = _runner;
        if (runner is null)
        {
            Feedback = "尚未载入受控计划。请点击「受控演示」打开仅用于测试的演示窗。";
            return;
        }

        var lastRecord = runner.Records.LastOrDefault();
        var detail = lastRecord?.Result is StepResultKind.NotDispatched or StepResultKind.Blocked
            ? lastRecord.Detail
            : string.Empty;
        var targetGone = IsTargetGoneDetail(detail);
        Feedback = runner.State switch
        {
            TaskRunState.AwaitingAuthorization => "等待你的决定：计划尚未获授权，当前未派发任何动作。可点击「批准并执行」或「拒绝」。",
            TaskRunState.Running => "正在执行已批准的普通步骤；不会越过敏感确认。",
            TaskRunState.AwaitingSensitiveConfirmation => "已停在敏感步骤前，尚未派发。请核对当前对象、内容和后果，再亲自点击下方确认按钮。",
            TaskRunState.Paused when targetGone
                => "受控演示窗已关闭或不可用，原授权已撤销，该步骤未派发。请取消本任务并重新载入受控演示。",
            TaskRunState.Paused when detail.Contains("content_changed", StringComparison.Ordinal)
                => "目标内容在授权后发生变化，原授权不能继续，本步骤未派发。请取消本任务后重新载入受控演示并授权。",
            TaskRunState.Paused when detail.Contains("reauthorization_required", StringComparison.Ordinal)
                => "计划或授权已变化，原授权失效，后续步骤未派发。请取消本任务后重新授权。",
            TaskRunState.Paused when _pauseReason == "speech_barge_in"
                => "检测到本地插话：已暂停任务派发，未派发后续步骤。需要时点击「继续」，敏感步骤仍须单独确认。",
            TaskRunState.Paused when _pauseReason == "capture_failed"
                => "观察源已失效或画面不可用：已暂停受控任务，未派发后续步骤。需要时请重新观察后明确点击「继续」。",
            TaskRunState.Paused when _pauseReason == "new_user_turn"
                => "你已开始新的输入：任务已暂停，未派发后续步骤。需要时点击「继续」，敏感步骤仍须单独确认。",
            TaskRunState.Paused when _pauseReason == "user_pause"
                => "已暂停任务。暂停期间不会派发后续步骤；点击「继续」后仍受原授权范围与敏感确认约束。",
            TaskRunState.Paused when _pauseReason == "sensitive_rejected"
                => "已拒绝该敏感步骤，目标保持不变。可点击「继续」重新进入确认，或取消任务。",
            TaskRunState.Paused when lastRecord?.Result == StepResultKind.Unknown
                => CanResume
                    ? "上一步结果未知（可能已生效）：不会重放该步骤。核对目标后可点「继续」仅处理后续步骤，或取消任务。"
                    : "上一步结果未知（可能已生效）：不会重放该步骤。目标或授权已不可继续，请取消任务后重新载入受控演示。",
            TaskRunState.Paused => $"任务已暂停，后续步骤未派发。{detail}",
            TaskRunState.Completed => $"已完成：全部步骤均已核验。执行计数={ExecutionCount}。敏感操作未重放。",
            TaskRunState.Rejected => "已拒绝计划：未执行任何步骤，没有派发任何动作。",
            TaskRunState.Cancelled => "任务已取消，授权已撤销。已写入或已发送的结果保留，不声称回滚。",
            TaskRunState.PartiallyCompleted => $"部分完成或结果未知：不会重放已派发步骤。执行计数={ExecutionCount}。",
            _ => $"任务状态：{runner.State}。执行计数={ExecutionCount}。"
        };
    }

    private bool IsTargetOperational
        => _window is { IsAlive: true } window && window.OwnsTarget();

    /// <summary>只把执行器明确的“受控目标已关闭/不可用”错误码判为目标丢失；不误伤遮挡故障或删除歧义。</summary>
    private static bool IsTargetGoneDetail(string detail)
        => detail.StartsWith("target_not_controlled_window", StringComparison.Ordinal)
           || detail.StartsWith("target_unavailable_while_reading_content", StringComparison.Ordinal)
           || detail.StartsWith("target_unavailable_after_verified_step", StringComparison.Ordinal)
           || detail.StartsWith("target_unavailable;", StringComparison.Ordinal);

    private void NotifyChanged() => Changed?.Invoke(this, EventArgs.Empty);

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;

        var runner = _runner;
        if (runner?.Plan is not null)
        {
            if (runner.State is TaskRunState.AwaitingAuthorization
                or TaskRunState.Running
                or TaskRunState.AwaitingSensitiveConfirmation
                or TaskRunState.Paused)
            {
                runner.Cancel();
            }
            else
            {
                _auth.RevokeTaskAuthorization(runner.Plan.TaskId);
            }
        }

        _window?.Dispose();
        _window = null;
        _runner = null;
    }
}

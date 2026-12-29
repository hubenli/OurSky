namespace OurSky.Automation.Execution;

using OurSky.Automation.Authorization;
using OurSky.Sessions;

[Obsolete("P2-B2：旧 v1 执行链已冻结，仅受控演示/回退（OURSKY_AGENT_ENGINE=v1）使用；一个版本后删除。新代码请用 v2 工具引擎（AgentLoop/ToolScheduler）。")]
public enum TaskRunState
{
    AwaitingAuthorization = 0,
    Running = 1,
    AwaitingSensitiveConfirmation = 2,
    Paused = 3,
    Completed = 4,
    Rejected = 5,
    Cancelled = 6,
    Unknown = 7,
    PartiallyCompleted = 8
}

[Obsolete("P2-B2：旧 v1 执行链已冻结，仅受控演示/回退（OURSKY_AGENT_ENGINE=v1）使用；一个版本后删除。新代码请用 v2 工具引擎（AgentLoop/ToolScheduler）。")]
public enum StepResultKind
{
    Succeeded = 0,
    Verified = 1,
    Blocked = 2,
    Unknown = 3,
    NotDispatched = 4
}

[Obsolete("P2-B2：旧 v1 执行链已冻结，仅受控演示/回退（OURSKY_AGENT_ENGINE=v1）使用；一个版本后删除。新代码请用 v2 工具引擎（AgentLoop/ToolScheduler）。")]
public sealed record StepRecord(int StepIndex, string Target, StepResultKind Result, string Detail);

/// <summary>故障注入，仅用于受控测试。</summary>
[Obsolete("P2-B2：旧 v1 执行链已冻结，仅受控演示/回退（OURSKY_AGENT_ENGINE=v1）使用；一个版本后删除。新代码请用 v2 工具引擎（AgentLoop/ToolScheduler）。")]
public enum StepFault
{
    None = 0,
    /// <summary>动作可能已发生但无法确认：结果未知，不得重放。</summary>
    CallbackTimeoutAfterTrigger = 1,
    /// <summary>输入只送达一部分。</summary>
    PartialInput = 2,
    /// <summary>目标被遮挡或不可用。</summary>
    TargetUnavailable = 3
}

/// <summary>
/// P5：授权控制与结果核验，只作用于 <see cref="ControlledTestWindow"/>。
/// - 批准绑定计划版本、目标、内容和步骤（指纹）。
/// - 发送、删除须单独的界面点击确认，一次确认只消费一次。
/// - 插话暂停后不再派发；拒绝不执行；结果未知不重放。
/// </summary>
[Obsolete("P2-B2：旧 v1 执行链已冻结，仅受控演示/回退（OURSKY_AGENT_ENGINE=v1）使用；一个版本后删除。新代码请用 v2 工具引擎（AgentLoop/ToolScheduler）。")]
public sealed class AuthorizedTaskRunner
{
    private readonly InMemoryAuthorizationService _auth;
    private readonly ControlledTestWindow _window;
    private readonly ActionExecutionCounter? _executionCounter;
    private readonly object _gate = new();
    private readonly List<StepRecord> _records = new();
    private readonly HashSet<int> _completed = new();
    private readonly HashSet<int> _unknown = new();
    private ActionPlan? _plan;
    private string? _approvedFingerprint;
    private int _nextStep;
    private long _dispatchCount;
    private bool _rejected;

    public AuthorizedTaskRunner(
        InMemoryAuthorizationService auth,
        ControlledTestWindow window,
        ActionExecutionCounter? executionCounter = null)
    {
        _auth = auth;
        _window = window;
        _executionCounter = executionCounter;
    }

    public TaskRunState State { get; private set; } = TaskRunState.AwaitingAuthorization;
    public bool TargetAvailable => _window.OwnsTarget();
    public long DispatchCount => Interlocked.Read(ref _dispatchCount);
    public IReadOnlyList<StepRecord> Records { get { lock (_gate) return _records.ToArray(); } }
    public ActionPlan? Plan => _plan;
    public SensitiveEntryPoint? PendingSensitiveEntry { get; private set; }

    /// <summary>正在等待用户单独界面确认的敏感步骤；其他状态返回 null。</summary>
    public PlannedAction? PendingSensitiveStep
    {
        get
        {
            var plan = _plan;
            if (plan is null || State != TaskRunState.AwaitingSensitiveConfirmation) return null;
            return _nextStep >= 0 && _nextStep < plan.Steps.Count ? plan.Steps[_nextStep] : null;
        }
    }

    /// <summary>故障注入：步骤序号 → 故障。</summary>
    public Dictionary<int, StepFault> Faults { get; } = new();

    /// <summary>模拟目标内容被用户改动（例如收件人被替换）。返回当前观察到的内容摘要。</summary>
    public Func<string>? ObservedContent { get; set; }

    private string? _contentAtApproval;

    public void Present(ActionPlan plan)
    {
        // 新计划覆盖旧计划时，旧计划的授权与待确认步骤一并失效。
        if (_plan is not null) _auth.RevokeTaskAuthorization(_plan.TaskId);
        _plan = plan;
        ResetProgress();
        _rejected = false;
        _approvedFingerprint = null;
        _contentAtApproval = null;
        PendingSensitiveEntry = null;
        State = TaskRunState.AwaitingAuthorization;
    }

    private void ResetProgress()
    {
        _nextStep = 0;
        _completed.Clear();
        _unknown.Clear();
        lock (_gate) _records.Clear();
    }

    /// <summary>用户批准普通步骤。绑定当前计划指纹；受控目标已关闭时不授予任何授权。</summary>
    public bool Approve()
    {
        if (_plan is null || _rejected || State != TaskRunState.AwaitingAuthorization) return false;
        if (!_window.OwnsTarget())
        {
            MarkTargetUnavailable("target_not_controlled_window_at_approval");
            return false;
        }

        string? observed = null;
        if (ObservedContent is not null)
        {
            try
            {
                observed = ObservedContent();
            }
            catch
            {
                // 读取目标内容期间窗口被销毁等：不写入授权，转入不可恢复暂停。
                MarkTargetUnavailable("target_unavailable_while_reading_content");
                return false;
            }
        }

        // 先成功读取基线，再写入授权，避免读取失败后残留有效授权。
        _approvedFingerprint = _auth.ComputePlanFingerprint(_plan);
        _contentAtApproval = observed;
        _auth.GrantTaskAuthorization(_plan);
        State = TaskRunState.Running;
        return true;
    }

    /// <summary>首次拒绝：不执行任何步骤。</summary>
    public void Reject()
    {
        _rejected = true;
        PendingSensitiveEntry = null;
        if (_plan is not null) _auth.RevokeTaskAuthorization(_plan.TaskId);
        State = TaskRunState.Rejected;
    }

    /// <summary>计划被修改（版本、目标、内容或步骤）后必须重新预览与授权。</summary>
    public void ReplacePlan(ActionPlan newPlan)
    {
        if (_plan is not null) _auth.RevokeTaskAuthorization(_plan.TaskId);
        _plan = newPlan;
        // 新计划必须从第一步重新执行；旧的已完成/未知集合与记录不能沿用。
        ResetProgress();
        _approvedFingerprint = null;
        _contentAtApproval = null;
        PendingSensitiveEntry = null;
        _rejected = false;
        State = TaskRunState.AwaitingAuthorization;
    }

    /// <summary>本地插话或用户暂停。仅已获授权且正在等待/执行的任务可暂停。</summary>
    public void Pause(string reason = "barge_in")
    {
        if (State is not (TaskRunState.Running or TaskRunState.AwaitingSensitiveConfirmation)) return;
        if (!_window.OwnsTarget())
        {
            MarkTargetUnavailable("target_not_controlled_window");
            return;
        }

        State = TaskRunState.Paused;
        lock (_gate) _records.Add(new StepRecord(_nextStep, "-", StepResultKind.NotDispatched, "paused:" + reason));
    }

    /// <summary>只读判断当前暂停任务是否仍可按原授权继续；供界面决定是否启用「继续」。</summary>
    public bool CanResumeByUser()
        => State == TaskRunState.Paused && _plan is not null && ApprovalStillValid(out _);

    /// <summary>用户明确继续。计划、内容或目标变化时不能继续，撤销旧授权并保持暂停。</summary>
    public bool ResumeByUser()
    {
        if (State != TaskRunState.Paused || _plan is null) return false;
        if (!ApprovalStillValid(out _))
        {
            _auth.RevokeTaskAuthorization(_plan.TaskId);
            PendingSensitiveEntry = null;
            return false;
        }

        State = _nextStep < _plan.Steps.Count && _plan.Steps[_nextStep].Sensitivity == ActionSensitivity.Sensitive
            && PendingSensitiveEntry is not null
            ? TaskRunState.AwaitingSensitiveConfirmation
            : TaskRunState.Running;
        return true;
    }

    private void MarkTargetUnavailable(string detail)
    {
        PendingSensitiveEntry = null;
        if (_plan is not null) _auth.RevokeTaskAuthorization(_plan.TaskId);
        State = TaskRunState.Paused;
        var step = _plan is not null && _nextStep >= 0 && _nextStep < _plan.Steps.Count
            ? _plan.Steps[_nextStep]
            : null;
        lock (_gate)
        {
            _records.Add(new StepRecord(
                step?.StepIndex ?? _nextStep,
                step?.TargetDescription ?? "-",
                step is null ? StepResultKind.NotDispatched : StepResultKind.Blocked,
                detail));
        }
    }

    public void Cancel()
    {
        PendingSensitiveEntry = null;
        if (_plan is not null) _auth.RevokeTaskAuthorization(_plan.TaskId);
        State = TaskRunState.Cancelled;
    }

    private bool ApprovalStillValid(out string reason)
    {
        reason = string.Empty;
        if (_plan is null || _approvedFingerprint is null)
        {
            reason = "not_authorized";
            return false;
        }

        var current = _auth.ComputePlanFingerprint(_plan);
        if (current != _approvedFingerprint || _auth.GetTaskAuthorization(_plan.TaskId)?.PlanFingerprint != current)
        {
            reason = "plan_changed";
            return false;
        }

        if (!_window.OwnsTarget())
        {
            reason = "target_unavailable";
            return false;
        }

        if (ObservedContent is not null)
        {
            string observed;
            try
            {
                observed = ObservedContent();
            }
            catch
            {
                reason = "target_unavailable";
                return false;
            }

            if (observed != _contentAtApproval)
            {
                reason = "content_changed";
                return false;
            }
        }

        return true;
    }

    /// <summary>执行到下一步需要等待、暂停或结束为止。</summary>
    public TaskRunState RunUntilBlocked()
    {
        while (State == TaskRunState.Running && _plan is not null && _nextStep < _plan.Steps.Count)
        {
            var step = _plan.Steps[_nextStep];
            if (!ApprovalStillValid(out var why))
            {
                _auth.RevokeTaskAuthorization(_plan.TaskId);
                PendingSensitiveEntry = null;
                State = TaskRunState.Paused;
                lock (_gate) _records.Add(new StepRecord(step.StepIndex, step.TargetDescription, StepResultKind.NotDispatched, why + "; reauthorization_required"));
                break;
            }

            if (step.Sensitivity == ActionSensitivity.Sensitive)
            {
                PendingSensitiveEntry ??= SensitiveEntryPoint.Button;
                State = TaskRunState.AwaitingSensitiveConfirmation;
                break;
            }

            if (!_auth.CanExecuteOrdinaryStep(_plan.TaskId, step, _auth.ComputePlanFingerprint(_plan)))
            {
                _auth.RevokeTaskAuthorization(_plan.TaskId);
                PendingSensitiveEntry = null;
                State = TaskRunState.Paused;
                break;
            }

            if (!ExecuteStep(step)) break;
        }

        if (State == TaskRunState.Running && _plan is not null && _nextStep >= _plan.Steps.Count)
        {
            State = _unknown.Count > 0 ? TaskRunState.PartiallyCompleted : TaskRunState.Completed;
        }

        // Completed 与 PartiallyCompleted 都是终态；部分输入/未知结果同样不得留下可复用授权。
        if (State is TaskRunState.Completed or TaskRunState.PartiallyCompleted && _plan is not null)
        {
            _auth.RevokeTaskAuthorization(_plan.TaskId);
        }

        return State;
    }

    /// <summary>敏感步骤入口：按钮、菜单、Delete 键都进入同一确认流程，不直接执行。</summary>
    public TaskRunState RequestSensitive(SensitiveEntryPoint entry)
    {
        if (_plan is null || _nextStep >= _plan.Steps.Count) return State;
        if (State is not (TaskRunState.Running or TaskRunState.AwaitingSensitiveConfirmation)) return State;
        var step = _plan.Steps[_nextStep];
        if (step.Sensitivity != ActionSensitivity.Sensitive) return State;
        PendingSensitiveEntry = entry;
        State = TaskRunState.AwaitingSensitiveConfirmation;
        return State;
    }

    /// <summary>界面点击确认。语音确认无效。</summary>
    public TaskRunState ConfirmSensitive(ConfirmationChannel channel)
    {
        if (_plan is null || State != TaskRunState.AwaitingSensitiveConfirmation || _nextStep >= _plan.Steps.Count)
        {
            return State;
        }

        var step = _plan.Steps[_nextStep];
        if (channel != ConfirmationChannel.UiClick)
        {
            lock (_gate) _records.Add(new StepRecord(step.StepIndex, step.TargetDescription, StepResultKind.NotDispatched, "confirmation_channel_rejected:" + channel));
            return State;
        }

        if (!ApprovalStillValid(out var why))
        {
            _auth.RevokeTaskAuthorization(_plan.TaskId);
            PendingSensitiveEntry = null;
            State = TaskRunState.Paused;
            lock (_gate) _records.Add(new StepRecord(step.StepIndex, step.TargetDescription, StepResultKind.NotDispatched, why + "; reauthorization_required"));
            return State;
        }

        var fp = _auth.ComputePlanFingerprint(_plan);
        _auth.RecordSensitiveConfirmation(new SensitiveConfirmation(
            _plan.TaskId, step.StepIndex, step.TargetDescription, step.InputPayload ?? string.Empty, step.ExpectedResult,
            DateTimeOffset.UtcNow, ConfirmationChannel.UiClick, fp));

        if (!_auth.TryConsumeSensitiveConfirmation(_plan.TaskId, step, fp))
        {
            lock (_gate) _records.Add(new StepRecord(step.StepIndex, step.TargetDescription, StepResultKind.Blocked, "confirmation_not_consumable"));
            return State;
        }

        PendingSensitiveEntry = null;
        State = TaskRunState.Running;
        ExecuteStep(step, sensitiveConfirmed: true);
        return RunUntilBlocked();
    }

    /// <summary>拒绝敏感步骤：对象保持不变。</summary>
    public TaskRunState RejectSensitive()
    {
        if (_plan is null || State != TaskRunState.AwaitingSensitiveConfirmation) return State;
        if (!_window.OwnsTarget())
        {
            MarkTargetUnavailable("target_not_controlled_window");
            return State;
        }

        var step = _plan.Steps[_nextStep];
        _auth.InvalidateSensitiveConfirmation(_plan.TaskId, step.StepIndex);
        lock (_gate) _records.Add(new StepRecord(step.StepIndex, step.TargetDescription, StepResultKind.NotDispatched, "sensitive_rejected"));
        PendingSensitiveEntry = null;
        State = TaskRunState.Paused;
        return State;
    }

    /// <summary>执行并核验一步。返回是否可以继续。</summary>
    private bool ExecuteStep(PlannedAction step, bool sensitiveConfirmed = false)
    {
        if (!_window.OwnsTarget())
        {
            MarkTargetUnavailable("target_not_controlled_window");
            return false;
        }

        if (_completed.Contains(step.StepIndex) || _unknown.Contains(step.StepIndex))
        {
            // 重复提交或可能已发生的动作不得重放
            lock (_gate) _records.Add(new StepRecord(step.StepIndex, step.TargetDescription, StepResultKind.NotDispatched, "duplicate_or_unknown_not_replayed"));
            _nextStep++;
            return true;
        }

        var fault = Faults.TryGetValue(step.StepIndex, out var f) ? f : StepFault.None;
        if (fault == StepFault.TargetUnavailable)
        {
            State = TaskRunState.Paused;
            lock (_gate) _records.Add(new StepRecord(step.StepIndex, step.TargetDescription, StepResultKind.Blocked, "target_unavailable_or_occluded"));
            return false;
        }

        Interlocked.Increment(ref _dispatchCount);
        _executionCounter?.Increment();
        var target = step.TargetDescription;

        if (fault == StepFault.CallbackTimeoutAfterTrigger)
        {
            var actionReturned = false;
            try { ApplyAction(step, sensitiveConfirmed, partial: false); actionReturned = true; } catch { /* 已计入未知，不重放 */ }
            if (actionReturned)
            {
                if (ObservedContent is not null)
                {
                    // 该动作可能已生效；接受它造成的状态作为新基线，继续时只从下一步开始，绝不重放本步。
                    try { _contentAtApproval = ObservedContent(); } catch { /* 目标不可读时由继续路径重新核对并阻断 */ }
                }
            }
            else
            {
                // 已派发后抛异常：不能假定目标仍可继续，撤销授权并让显式继续失败。
                _auth.RevokeTaskAuthorization(_plan!.TaskId);
                PendingSensitiveEntry = null;
            }

            _unknown.Add(step.StepIndex);
            lock (_gate) _records.Add(new StepRecord(step.StepIndex, target, StepResultKind.Unknown, "triggered_but_callback_timeout; not_replayed"));
            _nextStep++;
            State = TaskRunState.Paused;
            return false;
        }

        if (fault == StepFault.PartialInput)
        {
            try { ApplyAction(step, sensitiveConfirmed, partial: true); } catch { /* 已计入未知，不重放 */ }
            _unknown.Add(step.StepIndex);
            lock (_gate) _records.Add(new StepRecord(step.StepIndex, target, StepResultKind.Unknown, "partial_input; not_replayed"));
            _nextStep++;
            State = TaskRunState.PartiallyCompleted;
            return false;
        }

        (bool Ok, string Detail) applied;
        try
        {
            applied = ApplyAction(step, sensitiveConfirmed, partial: false);
        }
        catch
        {
            // 已派发后目标被销毁等异常：无法证明动作未发生，按未知处理，禁止重放，也不再保留可继续授权。
            _auth.RevokeTaskAuthorization(_plan!.TaskId);
            PendingSensitiveEntry = null;
            _unknown.Add(step.StepIndex);
            lock (_gate) _records.Add(new StepRecord(step.StepIndex, target, StepResultKind.Unknown, "action_threw_result_unknown; not_replayed"));
            _nextStep++;
            State = TaskRunState.Paused;
            return false;
        }

        if (!applied.Ok)
        {
            lock (_gate) _records.Add(new StepRecord(step.StepIndex, target, StepResultKind.Blocked, applied.Detail));
            State = TaskRunState.Paused;
            return false;
        }

        bool verified;
        var verifyReadFailed = false;
        try
        {
            verified = Verify(step);
        }
        catch
        {
            verified = false;
            verifyReadFailed = true;
        }

        lock (_gate) _records.Add(new StepRecord(step.StepIndex, target, verified ? StepResultKind.Verified : StepResultKind.Unknown,
            verified ? "verified_on_controlled_window" : "result_not_proven"));
        if (!verified)
        {
            _unknown.Add(step.StepIndex);
            _nextStep++;
            if (verifyReadFailed)
            {
                // 核验时目标已不可读，不能保留可继续授权。
                _auth.RevokeTaskAuthorization(_plan!.TaskId);
                PendingSensitiveEntry = null;
            }

            State = TaskRunState.Paused;
            return false;
        }

        _completed.Add(step.StepIndex);
        _nextStep++;

        // 已验证的步骤会按批准内容改变目标状态；把基线推进到核验后的状态，
        // 之后若目标再被改动，ApprovalStillValid 仍能识别为 content_changed。
        // 最后一步无需再读目标；读取期间目标若被销毁，则撤销授权并暂停，不吸收异常状态。
        if (_plan is not null && _nextStep < _plan.Steps.Count && ObservedContent is not null)
        {
            try
            {
                _contentAtApproval = ObservedContent();
            }
            catch
            {
                MarkTargetUnavailable("target_unavailable_after_verified_step");
                return false;
            }
        }

        return true;
    }

    private (bool Ok, string Detail) ApplyAction(PlannedAction step, bool sensitiveConfirmed, bool partial)
    {
        var target = step.TargetDescription;
        switch (step.Kind)
        {
            case ActionKind.TypeText:
            {
                var payload = step.InputPayload ?? string.Empty;
                if (partial) payload = payload.Substring(0, payload.Length / 2);
                if (target == "input") { _window.SetInput(payload); return (true, "typed"); }
                if (target == "notes") { _window.AppendNotes(payload); return (true, "typed"); }
                return (false, "unknown_target");
            }
            case ActionKind.Click:
            {
                if (target == "preview") { _window.ClickPreview(); return (true, "clicked"); }
                if (target == "send")
                {
                    if (!sensitiveConfirmed) return (false, "send_requires_confirmation");
                    _window.ClickSend();
                    return (true, "sent");
                }

                if (target.StartsWith("file:", StringComparison.Ordinal))
                {
                    var name = target[5..];
                    var matches = _window.SelectFileExact(name);
                    return matches == 1 ? (true, "selected") : (false, matches == 0 ? "file_not_found" : "file_ambiguous");
                }

                if (target.StartsWith("delete:", StringComparison.Ordinal))
                {
                    if (!sensitiveConfirmed) return (false, "delete_requires_confirmation");
                    var name = target[7..];
                    if (_window.SelectedFile != name)
                    {
                        var m = _window.SelectFileExact(name);
                        if (m != 1) return (false, "delete_target_not_unique");
                    }

                    return _window.DeleteSelectedFile() ? (true, "deleted_from_simulated_list") : (false, "nothing_selected");
                }

                return (false, "unknown_target");
            }
            case ActionKind.Scroll:
            {
                if (target == "files" && int.TryParse(step.InputPayload, out var idx))
                {
                    _window.ScrollFilesTo(idx);
                    return (true, "scrolled");
                }

                return (false, "unknown_target");
            }
            case ActionKind.Hotkey:
            {
                if (target == "notes-find" && step.InputPayload is not null)
                {
                    return _window.FindAndSelectInNotes(step.InputPayload) ? (true, "found") : (false, "not_found");
                }

                return (false, "unknown_target");
            }
            default:
                return (false, "unsupported_action");
        }
    }

    private bool Verify(PlannedAction step)
    {
        var target = step.TargetDescription;
        switch (step.Kind)
        {
            case ActionKind.TypeText:
                if (target == "input") return _window.InputText == (step.InputPayload ?? string.Empty);
                if (target == "notes") return _window.NotesText.EndsWith(step.InputPayload ?? string.Empty, StringComparison.Ordinal);
                return false;
            case ActionKind.Click:
                if (target == "preview") return _window.PreviewText == "预览: " + _window.InputText;
                if (target == "send") return _window.SendCount >= 1;
                if (target.StartsWith("file:", StringComparison.Ordinal)) return _window.SelectedFile == target[5..];
                if (target.StartsWith("delete:", StringComparison.Ordinal)) return !_window.Files.Contains(target[7..]);
                return false;
            case ActionKind.Scroll:
                return int.TryParse(step.InputPayload, out var idx) && _window.TopIndex == idx;
            case ActionKind.Hotkey:
                return target == "notes-find" && _window.NotesSelection == step.InputPayload;
            default:
                return false;
        }
    }

    public IReadOnlyList<int> CompletedSteps => _completed.OrderBy(i => i).ToArray();
}

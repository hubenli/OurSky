// P2-B2 过渡：旧 v1 执行链已标 [Obsolete]，本版本保留（一个版本后随旧链删除代码与测试）。届时移除本抑制。
#pragma warning disable CS0618
using System.Text;
using System.Windows;
using OurSky.Automation.Authorization;
using OurSky.Automation.Execution;

namespace OurSky.Desktop;

public partial class MainWindow
{
    private void OnTaskAuthorizationChanged(object? sender, EventArgs e)
    {
        if (Dispatcher.HasShutdownStarted || Dispatcher.HasShutdownFinished) return;
        Dispatcher.Invoke(() =>
        {
            RenderTaskAuthorization();
            RefreshStatus();
        });
    }

    private void OnLocalBargeIn(object? sender, EventArgs e)
    {
        Dispatcher.BeginInvoke(() =>
        {
            if (_closed) return;
            var hadPendingReply = _pendingAsk is not null;
            var hadDesktopTask = _desktopWork is not null;
            // 边听边做：插话只停播报并按住安全点门控，不取消桌面任务（任务保留，转写分类后继续/改口/停止）。
            var pausedControlled = _taskAuth.Pause("speech_barge_in");
            if (_desktopWork is null) CancelPendingAsk();
            if (hadDesktopTask) _v2Gate?.Hold(VoiceGateTimeout);
            _speech.StopPlayback();
            DismissCaption();
            if (pausedControlled)
            {
                ShowMessage("检测到本地插话，已停播并暂停受控任务。");
            }
            else if (hadDesktopTask)
            {
                ShowMessage("检测到插话，已停播并暂缓派发；任务保留。");
            }
            else if (hadPendingReply)
            {
                ShowMessage("已打断当前回答。");
            }
            RefreshStatus();
        });
    }

    private void RenderTaskAuthorization()
    {
        var state = _taskAuth.State;
        TaskPanel.Visibility = state is null ? Visibility.Collapsed : Visibility.Visible;
        TaskStateText.Text = state switch
        {
            null => "未载入",
            TaskRunState.AwaitingAuthorization => "等待授权",
            TaskRunState.Running => "执行中",
            TaskRunState.AwaitingSensitiveConfirmation => "等待敏感确认",
            TaskRunState.Paused => "已暂停",
            TaskRunState.Completed => "已完成",
            TaskRunState.Rejected => "已拒绝",
            TaskRunState.Cancelled => "已取消",
            TaskRunState.PartiallyCompleted => "部分完成",
            TaskRunState.Unknown => "结果未知",
            _ => state.Value.ToString()
        };
        TaskHintText.Text = "操作仅作用于受控测试窗。发送、删除等步骤需要单独确认。";
        TaskFeedbackText.Text = _taskAuth.Feedback;
        TaskPlanText.Text = BuildTaskPlanText();

        var prompt = _taskAuth.PendingSensitive;
        if (prompt is null)
        {
            SensitivePanel.Visibility = Visibility.Collapsed;
            SensitiveSummaryText.Text = string.Empty;
            ConfirmSensitiveButton.Content = "确认执行此步骤";
        }
        else
        {
            SensitivePanel.Visibility = Visibility.Visible;
            SensitiveSummaryText.Text =
                $"对象：{prompt.ObjectSummary}\n内容：{prompt.ContentSummary}\n后果：{prompt.ConsequenceSummary}\n触发入口：{EntryPointLabel(prompt.EntryPoint)}";
            ConfirmSensitiveButton.Content = prompt.ObjectSummary.Contains("「发送」按钮", StringComparison.Ordinal)
                ? "确认发送"
                : "确认执行此步骤";
        }

        ApproveTaskButton.IsEnabled = state == TaskRunState.AwaitingAuthorization;
        RejectTaskButton.IsEnabled = state == TaskRunState.AwaitingAuthorization;
        PauseTaskButton.IsEnabled = state is TaskRunState.Running or TaskRunState.AwaitingSensitiveConfirmation;
        ResumeTaskButton.IsEnabled = state == TaskRunState.Paused && _taskAuth.CanResume;
        CancelTaskButton.IsEnabled = state is TaskRunState.AwaitingAuthorization
            or TaskRunState.Running
            or TaskRunState.AwaitingSensitiveConfirmation
            or TaskRunState.Paused;
        ConfirmSensitiveButton.IsEnabled = _taskAuth.CanConfirmSensitive;
        RejectSensitiveButton.IsEnabled = prompt is not null;
    }

    private string BuildTaskPlanText()
    {
        if (!_taskAuth.HasTask || _taskAuth.Plan is null)
        {
            return "（尚无受控任务。这里只执行本地固定的受控演示计划。）";
        }

        var plan = _taskAuth.Plan;
        var sb = new StringBuilder();
        var app = plan.TargetApplication == ControlledTestWindow.TitlePrefix
            ? "OurSky 受控测试窗（仅演示）"
            : plan.TargetApplication;
        sb.AppendLine($"计划 v{plan.PlanVersion} · {app}");
        sb.AppendLine($"目标：{plan.Goal}");
        foreach (var step in plan.Steps)
        {
            var target = step.TargetDescription switch
            {
                "input" => "受控测试窗输入框",
                "preview" => "预览按钮",
                "send" => "发送按钮",
                _ => step.TargetDescription
            };
            var kind = step.Kind switch
            {
                ActionKind.TypeText => "输入文本",
                ActionKind.Click => "点击",
                ActionKind.Scroll => "滚动",
                ActionKind.Hotkey => "快捷键",
                _ => step.Kind.ToString()
            };
            var payload = step.Kind == ActionKind.TypeText ? $"；内容「{step.InputPayload}」" : string.Empty;
            var sensitive = step.Sensitivity == ActionSensitivity.Sensitive ? " [敏感·须单独确认]" : string.Empty;
            sb.AppendLine($"{step.StepIndex}. {kind} → {target}{payload}{sensitive}");
        }

        var records = _taskAuth.Records;
        if (records.Count > 0)
        {
            sb.AppendLine("执行记录：");
            foreach (var record in records)
            {
                var result = record.Result switch
                {
                    StepResultKind.Succeeded => "已派发",
                    StepResultKind.Verified => "已核验",
                    StepResultKind.Blocked => "被阻止",
                    StepResultKind.Unknown => "结果未知",
                    StepResultKind.NotDispatched => "未派发",
                    _ => record.Result.ToString()
                };
                sb.AppendLine($"  {record.StepIndex}. {result} · {record.Detail}");
            }
        }

        return sb.ToString().TrimEnd();
    }

    private static string EntryPointLabel(SensitiveEntryPoint entryPoint) => entryPoint switch
    {
        SensitiveEntryPoint.Button => "按钮",
        SensitiveEntryPoint.Menu => "菜单",
        SensitiveEntryPoint.DeleteKey => "Delete 键",
        SensitiveEntryPoint.EquivalentHotkey => "等效快捷键",
        _ => entryPoint.ToString()
    };

    private void ControlledDemoButton_OnClick(object sender, RoutedEventArgs e)
    {
        CancelDesktop();
        CancelPendingAsk();
        try
        {
            _taskAuth.StartControlledDemo(_sessions.CurrentSessionId);
            _speech.ResumeDispatchAfterUserTurn();
            SetDetailsVisible(true);
            // 这是开发诊断用的受控演示，保留手动批准按钮以验证 P5 状态机；真实桌面任务不再使用该审批模式。
            ShowMessage("已载入诊断演示计划，等待手动批准。");
        }
        catch (Exception ex)
        {
            MessageBox.Show(this, ex.Message, "OurSky");
        }
    }

    private void ApproveTaskButton_OnClick(object sender, RoutedEventArgs e) => _taskAuth.ApprovePlan();

    private void RejectTaskButton_OnClick(object sender, RoutedEventArgs e) => _taskAuth.RejectPlan();

    private void PauseTaskButton_OnClick(object sender, RoutedEventArgs e) => _taskAuth.Pause("user_pause");

    private void ResumeTaskButton_OnClick(object sender, RoutedEventArgs e)
    {
        // 只有用户明确点击继续才清除本地插话造成的语音派发暂停。
        if (_taskAuth.ResumeByUser()) _speech.ResumeDispatchAfterUserTurn();
    }

    private void CancelTaskButton_OnClick(object sender, RoutedEventArgs e)
    {
        if (_taskAuth.CancelTask("user_cancel")) _speech.ResumeDispatchAfterUserTurn();
    }

    private void ConfirmSensitiveButton_OnClick(object sender, RoutedEventArgs e) => _taskAuth.ConfirmSensitiveByUiClick();

    private void RejectSensitiveButton_OnClick(object sender, RoutedEventArgs e) => _taskAuth.RejectSensitive();

    private void OnObservationInvalidated(string reason)
    {
        if (_taskAuth.State is TaskRunState.Running or TaskRunState.AwaitingSensitiveConfirmation)
        {
            _taskAuth.Pause(reason);
        }
        else if (_taskAuth.State == TaskRunState.AwaitingAuthorization)
        {
            // 尚未授权的候选计划不能留到观察源失效后再被批准。
            _taskAuth.CancelTask(reason);
        }
    }

}

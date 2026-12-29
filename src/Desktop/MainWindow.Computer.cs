// P2-B2 过渡：旧 v1 执行链已标 [Obsolete]，本版本保留（一个版本后随旧链删除代码与测试）。届时移除本抑制。
#pragma warning disable CS0618
using System.Text;
using System.Windows;
using OurSky.Automation.Execution;
using OurSky.Capture;
using OurSky.Sessions;
using OurSky.Vision;
using OurSky.Vision.DeepSeek;

namespace OurSky.Desktop;

public partial class MainWindow
{
    private readonly IComputerPlanner _planner;
    private readonly ComputerTaskRunner _computer;
    private readonly OurSky.Agent.AgentRuntimeService _agentRuntime;
    private readonly RecentConversation _conversation;
    private readonly TimelineMemory _timeline;
    /// <summary>P2-B5：当前任务的窗口绑定；切屏不动它。</summary>
    private OurSky.Agent.TaskBinding? _taskBinding;
    private bool _watchingPlan;
    private string? _progress;

    private void EndPlanningWatch()
    {
        if (!_watchingPlan) return;
        _mouse.Reset();
        _inputGuard?.WatchMouse(false);
        _watchingPlan = false;
    }

    private async Task ApproveAsync(string title, string summary, bool critical, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        var approval = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        _approval = approval;
        Topmost = true;
        _inputGuard?.WatchMouse(false);
        DismissCaption();
        DesktopTaskTitle.Text = title.Length <= 100 ? title : title[..100] + "…";
        DesktopTaskSummary.Text = summary;
        AllowDesktopButton.Content = critical ? "单独确认此步骤" : "允许本次任务";
        AllowDesktopButton.Focusable = !critical;
        DesktopTaskPanel.Visibility = Visibility.Visible;
        DesktopSummaryScroll.ScrollToHome();
        ReplyText.Text = critical ? "需要单独确认，语音不能批准。" : "请核对后允许本次任务。";
        RefreshLiveBar();
        await approval.Task.WaitAsync(token);
        token.ThrowIfCancellationRequested();
        ClearDesktopPreview();
        if (_inputGuard?.WatchMouse(true) == false)
            throw new InvalidOperationException("无法检测鼠标接管，已停止。");
        RefreshLiveBar();
        await Task.Delay(100, token);
    }

    private async Task RunModelTaskAsync(string text)
    {
        if (UseToolAgentV2())
        {
            await RunAgentV2Async(text);
            return;
        }
        // 2026-12-28 用户要求：沿用同一套交互模式——完全权限下关键步骤不再手动确认。
        var autoConfirm = OurSky.Agent.AgentPermissionPolicy.FromEnvironment().Mode == OurSky.Agent.AgentInteractionMode.Full;
        _taskAuth.CancelTask("model_task");
        DismissCaption();
        ClearAnnotations();
        RenderPlanPreview(null, false);
        SetDetailsVisible(false);
        InputBox.Clear();
        using var work = new CancellationTokenSource();
        var token = work.Token;
        _pendingAsk = work;
        RefreshStatus();
        try
        {
            // 先发送文字。聊天和澄清不附图，确有需要时才启动整屏采集；统计从本任务开始时归零。
            _planner.ResetStats();
            var plan = await _planner.PlanAsync(text, null, token);
            token.ThrowIfCancellationRequested();
            CaptureFrame? frame = null;
            if (plan.Status is "observe" or "plan")
            {
                if (_sessions.State != SessionLifecycleState.Observing)
                {
                    _pendingAsk = null;
                    if (!await StartObservationAsync(forQuestion: true) || _closed || _stopping) return;
                    _pendingAsk = work;
                }
                if (_fullPermission)
                {
                    if (_inputGuard?.WatchMouse(true) == false) throw new InvalidOperationException("无法检测鼠标接管。");
                    _watchingPlan = true;
                }
                for (var i = 0; i < 60 && !_capture.HasValidFrame; i++) await Task.Delay(50, token);
                if (plan.Status == "observe")
                {
                    // 只有首轮确实要求看屏才带着当前单帧重新规划；已经给出完整计划时保留它，避免重复计费与模型重抽样改变步骤。
                    int revision;
                    do
                    {
                        await _mouse.WaitAsync(token);
                        revision = _mouse.Revision;
                        frame = _capture.TryGetLatestFrame() ?? throw new InvalidOperationException("未取得当前画面。");
                        plan = await _planner.PlanAsync(text, frame, token);
                        await _mouse.WaitAsync(token);
                    } while (revision != _mouse.Revision);
                }
                else
                {
                    frame = _capture.TryGetLatestFrame() ?? throw new InvalidOperationException("未取得当前画面。");
                }
            }

            if (plan.Status == "clarify")
            {
                var message = _conversation.Ask(text, plan.Message)
                    ? plan.Message : "这次没能核对任务。请用一句话重新说清要做的事和目标。";
                _conversation.Remember(text, message);
                ShowMessage(message);
                _ = _voice.SpeakAsync(message);
                return;
            }
            if (plan.Status is "answer" or "blocked")
            {
                _conversation.CompleteTask();
                _conversation.Remember(text, plan.Message);
                ShowMessage(plan.Message);
                _ = _voice.SpeakAsync(plan.Message);
                return;
            }
            if (frame == null || plan.Status != "plan" || plan.Steps == null || ComputerPolicy.ReadOnly(text))
                throw new InvalidOperationException("未形成可执行的任务。请具体说明操作对象和目标。");
            ComputerPolicy.Validate(plan.Steps);
            _conversation.CompleteTask();
            _watchingPlan = false;
            _pendingAsk = null;
            _desktopWork = work;
            var summary = new StringBuilder();
            summary.AppendLine("你的指令 · " + text);
            summary.AppendLine("执行时会打开或切换到下列步骤涉及的应用。");
            for (var i = 0; i < plan.Steps.Length; i++)
            {
                var step = plan.Steps[i];
                summary.AppendLine($"{i + 1}. {step.Description}");
                summary.AppendLine($"   {step.Expected}" + (ComputerPolicy.NeedsConfirmation(step, step.Target) && !autoConfirm ? "（单独确认）" : ""));
            }
            if (!autoConfirm)
                await ApproveAsync("任务预览 · " + plan.Message, summary.ToString(), false, token);
            else if (_inputGuard?.WatchMouse(true) == false)
                throw new InvalidOperationException("无法检测鼠标接管，已停止。");

            async Task Confirm(ComputerTarget target, int index)
            {
                if (autoConfirm) return;
                var details = new StringBuilder();
                details.AppendLine("你的指令 · " + text);
                details.AppendLine(target.Step.Description);
                if (target.Window != null) details.AppendLine($"窗口 · {target.Window.Title}");
                if (!string.IsNullOrWhiteSpace(target.Control)) details.AppendLine($"实际目标 · {target.Control}");
                foreach (var prior in plan.Steps.Take(index).Where(s => s.Kind == "TypeText"))
                    details.AppendLine("已输入 · " + prior.Value);
                details.AppendLine("后果 · " + target.Step.Expected);
                await ApproveAsync($"第 {index + 1} 步需要单独确认", details.ToString(), true, token);
            }

            var revisionLines = new List<string>();
            var result = await _computer.RunAsync(text, plan.Steps, frame, Confirm, status =>
            {
                _progress = status;
                ReplyText.Text = status;
                RefreshLiveBar();
            }, token, progress =>
            {
                _progress = $"已完成 {progress.CompletedActions} · 剩余 {progress.RemainingActions} · 计划 v{progress.PlanVersion}"
                    + $" · 重规划 {progress.Replans} · 恢复 {progress.Recoveries} · 用时 {progress.Elapsed.TotalSeconds:0}s"
                    + $" · 模型调用 {progress.ModelCalls} · tokens {progress.PromptTokens}+{progress.CompletionTokens}";
                if (progress.PlanVersion > 1 && (revisionLines.Count == 0 || revisionLines[^1] != progress.Detail))
                    revisionLines.Add(progress.Detail);
                ReplyText.Text = revisionLines.Count > 0 ? _progress + "\n" + string.Join("\n", revisionLines.TakeLast(3)) : progress.Detail;
                RefreshLiveBar();
            });
            token.ThrowIfCancellationRequested();
            _conversation.Remember(text, result);
            ShowMessage(result);
            _ = _voice.SpeakAsync(result);
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        catch (Exception ex)
        {
            if (!token.IsCancellationRequested)
            {
                var message = ex switch
                {
                    InvalidOperationException or VisionServiceException => ex.Message,
                    TimeoutException => "定位控件超时，已停止。",
                    _ => "无法核验当前操作，已停止。"
                };
                var shown = message + (_desktopWork == work ? " 已派发的动作不会自动重放。" : "");
                _conversation.Remember(text, shown);
                ShowMessage(shown);
            }
        }
        finally
        {
            if (_pendingAsk == work)
            {
                EndPlanningWatch();
                _pendingAsk = null;
            }
            if (_desktopWork == work)
            {
                Topmost = true;
                _desktopWork = null;
                _mouse.Reset();
                _progress = null;
                _inputGuard?.WatchMouse(false);
                ClearDesktopPreview();
            }
            if (!_closed) RefreshStatus();
        }
    }
}

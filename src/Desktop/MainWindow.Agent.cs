using System.IO;
using System.Windows.Threading;
using OurSky.Agent;

namespace OurSky.Desktop;

public partial class MainWindow
{
    /// <summary>R5：默认使用 v0.2 工具引擎；显式设置 OURSky_AGENT_ENGINE=v1 可回退冻结的旧链。</summary>
    internal static bool UseToolAgentV2() =>
        !string.Equals(Environment.GetEnvironmentVariable("OURSKY_AGENT_ENGINE")?.Trim(), "v1", StringComparison.OrdinalIgnoreCase);

    private async Task RunAgentV2Async(string text)
    {
        if (_agentRuntime is null) throw new InvalidOperationException("工具引擎未初始化。");
        DismissCaption();
        ClearAnnotations();
        SetDetailsVisible(false);
        InputBox.Clear();
        using var work = new CancellationTokenSource();
        var token = work.Token;
        _pendingAsk = work;
        _desktopWork = work;
        _steering = new AgentSteering();
        var gate = new AgentExecutionGate();
        _v2Gate = gate;
        // P2-B5：任务绑定目标窗口；切屏只改观察来源，不改目标、不取消任务。
        _taskBinding = WindowsGuiBackend.SceneWindow() is { } bound
            ? TaskBinding.FromWindow(bound.Handle.ToInt64(), bound.Title)
            : null;
        RefreshStatus();
        try
        {
            if (_inputGuard?.WatchMouse(true) != true) throw new InvalidOperationException("无法检测鼠标接管，已停止。");
            await Task.Delay(100, token);

            async Task<bool> Confirm(ToolCall call, CancellationToken ct)
            {
                // 完全权限：关键步骤直接放行（AgentRuntimeService 已在接线层自动放行；此处兜底防止误弹确认）。
                if (AgentPermissionPolicy.FromEnvironment().Mode == AgentInteractionMode.Full) return true;
                var details = ToolConfirmation.Describe(call);
                await Dispatcher.InvokeAsync(() => ApproveAsync("关键步骤需要确认 · " + call.Name, details, critical: true, ct)).Task.Unwrap();
                return true;
            }

            void Progress(AgentProgress p)
            {
                if (_closed) return;
                _ = Dispatcher.InvokeAsync(() =>
                {
                    if (_closed || token.IsCancellationRequested || _desktopWork != work) return;
                    _progress = p.Message;
                    ReplyText.Text = p.Message;
                    RefreshLiveBar();
                });
            }

            // C-2：会话用量阈值（默认关闭，预算未配置时不询问）。每跨一个阈值档位询问一次，需点「允许本次任务」继续。
            async Task OnUsage(long promptTokens, long completionTokens, CancellationToken ct)
            {
                var total = _sessionUsage.TotalTokens + promptTokens + completionTokens;
                var budget = AgentUsagePolicy.BudgetTokens;
                if (budget <= 0) return;
                var percent = AgentUsagePolicy.PausePercent;
                var level = SessionUsage.Level(total, budget, percent);
                if (level < 1 || level <= _usageAskedLevel) return;
                _usageAskedLevel = level;
                var summary = $"本次会话已用约 {total} / {budget} tokens（约 {SessionUsage.PercentOf(total, budget):0}%），达到 {percent}% 阈值。\n点击「允许本次任务」继续；取消则停止当前任务。";
                await Dispatcher.InvokeAsync(() => ApproveAsync($"会话用量已达 {percent}%（第 {level} 档）", summary, critical: false, ct)).Task.Unwrap();
            }

            var history = _conversation.Turns.SelectMany(t => new[]
            {
                new AgentMessage(AgentRole.User, t.Question), new AgentMessage(AgentRole.Assistant, t.Answer)
            }).ToArray();
            var pointerSink = AgentPointerFeedback.Enabled && _overlayWindow is { } overlay
                ? new OverlayPointerSink(overlay) : null;
            var result = await _agentRuntime.RunAsync(text, Confirm, Progress, token, history, _steering, pointerSink, gate, OnUsage);
            token.ThrowIfCancellationRequested();
            _sessionUsage.Record(result.PromptTokens, result.CompletionTokens, result.ModelCalls);
            UpdateUsageText();
            _conversation.Remember(text, result.FinalMessage);
            // S3-A：把任务结果记入时间线（仅内存、脱敏），便于「刚才那个结果」回溯。
            _timeline.Add(_taskBinding?.WindowTitle ?? "agent", $"{text} → {result.FinalMessage}");
            ShowMessage(result.FinalMessage);
            _ = _voice.SpeakAsync(result.FinalMessage);
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        catch (Exception ex)
        {
            if (!token.IsCancellationRequested)
            {
                var message = ex is InvalidOperationException or AgentProtocolException or AgentHttpException
                    ? "工具引擎已停止：" + ex.Message
                    : "工具引擎执行失败，已停止。";
                _conversation.Remember(text, message);
                ShowMessage(message);
            }
        }
        finally
        {
            if (_pendingAsk == work) _pendingAsk = null;
            if (_desktopWork == work)
            {
                Topmost = true;
                _desktopWork = null;
                _taskBinding = null;
                _mouse.Reset();
                _progress = null;
                _inputGuard?.WatchMouse(false);
                ClearDesktopPreview();
                _steering = null;
            }
            gate.Release();
            if (ReferenceEquals(_v2Gate, gate)) _v2Gate = null;
            if (!_closed) RefreshStatus();
        }
    }

    /// <summary>S1-E 落点提示：把调度器的 Show/Clear 转发到透明标注层；仅当 OURSKEY_AGENT_POINTER_FEEDBACK 开启时创建。</summary>
    private sealed class OverlayPointerSink(AnnotationOverlayWindow overlay) : OurSky.Agent.IAgentPointerSink
    {
        public void Show(OurSky.Agent.AgentPointerHint hint)
        {
            if (overlay.Dispatcher.CheckAccess()) overlay.ShowPointerHint(hint);
            else overlay.Dispatcher.BeginInvoke(() => overlay.ShowPointerHint(hint));
        }
        public void Clear()
        {
            if (overlay.Dispatcher.CheckAccess()) overlay.ClearPointerHint();
            else overlay.Dispatcher.BeginInvoke(overlay.ClearPointerHint);
        }
    }
}

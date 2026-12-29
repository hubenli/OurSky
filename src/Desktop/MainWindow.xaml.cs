// P2-B2 过渡：旧 v1 执行链已标 [Obsolete]，本版本保留（一个版本后随旧链删除代码与测试）。届时移除本抑制。
#pragma warning disable CS0618
using System.Runtime.InteropServices;
using System.Text;
using System.Windows;
using System.Windows.Input;
using System.Windows.Interop;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using OurSky.Annotations;
using OurSky.Agent;
using OurSky.Automation.Authorization;
using OurSky.Automation.Execution;
using OurSky.Capture;
using OurSky.Configuration;
using OurSky.Sessions;
using OurSky.Speech;
using OurSky.Vision;

namespace OurSky.Desktop;

public partial class MainWindow : Window
{
    private const int WmWtsSessionChange = 0x02B1;
    private const int WtsSessionLock = 0x7;
    private const int WtsSessionUnlock = 0x8;
    private const int NotifyForThisSession = 0;

    private readonly ISessionCoordinator _sessions;
    private readonly IHotkeyService _hotkeys;
    private readonly AnnotationOverlayLocator _annotationLocator;
    private readonly ISessionResourceHub _resources;
    private readonly IScreenCaptureService _capture;
    private readonly ImageRequestGate _imageGate;
    private readonly VisionAskOrchestrator _visionAsk;
    private readonly LocalScreenReader _reader;
    private readonly VisionAccess _visionAccess;
    private readonly IOptions<CloudServicesOptions> _cloudOptions;
    private readonly ModelProfilesStore _modelProfiles;
    private readonly ActionExecutionCounter _executionCounter;
    private readonly SpeechInteractionCoordinator _speech;
    private readonly TaskAuthorizationController _taskAuth;
    private readonly OurSky.Diagnostics.IDiagnosticSink? _diagnostics;
    private bool _imeComposing;
    private bool _sessionNotifyRegistered;
    private bool _choosingSource;
    private bool _stopping;
    private bool _closed;
    private bool _suppressPendingAnnotations;
    /// <summary>2026-12-29：锁屏暂停后记住「解锁自动恢复观察」，用户停止会话/改选源/其它失败时清除。</summary>
    private bool _autoResumeOnUnlock;
    private CancellationTokenSource? _pendingAsk;
    private AnnotationOverlayWindow? _overlayWindow;
    private AnnotationSet? _lastAnnotations;
    private AnnotationAnchor? _anchor;
    private string? _lastUserAsk;
    /// <summary>C-2：本次会话的模型用量（任务结束后累计）；无 key 时不显示。</summary>
    private readonly OurSky.Agent.SessionUsage _sessionUsage = new();
    private int _usageAskedLevel;

    public MainWindow() : this(App.Services)
    {
    }

    /// <summary>供 WPF 启动与测试注入服务容器；界面逻辑不直接依赖全局定位器。</summary>
    internal MainWindow(IServiceProvider services)
    {
        InitializeComponent();
        _sessions = services.GetRequiredService<ISessionCoordinator>();
        _hotkeys = services.GetRequiredService<IHotkeyService>();
        _annotationLocator = services.GetRequiredService<AnnotationOverlayLocator>();
        _resources = services.GetRequiredService<ISessionResourceHub>();
        _capture = services.GetRequiredService<IScreenCaptureService>();
        _imageGate = services.GetRequiredService<ImageRequestGate>();
        _visionAsk = services.GetRequiredService<VisionAskOrchestrator>();
        _reader = services.GetRequiredService<LocalScreenReader>();
        _visionAccess = services.GetRequiredService<VisionAccess>();
        _cloudOptions = services.GetRequiredService<IOptions<CloudServicesOptions>>();
        // 多模型配置：启动时加载已保存配置并应用到共享的 CloudServicesOptions。
        _modelProfiles = services.GetRequiredService<ModelProfilesStore>();
        _desktop = services.GetRequiredService<IDesktopController>();
        _mouse = services.GetRequiredService<MousePriority>();
        _mouse.Changed += RefreshLiveBar;
        _planner = services.GetRequiredService<IComputerPlanner>();
        _computer = services.GetRequiredService<ComputerTaskRunner>();
        _agentRuntime = services.GetRequiredService<OurSky.Agent.AgentRuntimeService>();
        BindCompanionHub(services.GetService(typeof(OurSky.Agent.CompanionHub)) as OurSky.Agent.CompanionHub);
        _conversation = services.GetRequiredService<RecentConversation>();
        _timeline = services.GetRequiredService<TimelineMemory>();
        _executionCounter = services.GetRequiredService<ActionExecutionCounter>();
        _speech = services.GetRequiredService<SpeechInteractionCoordinator>();
        _voice = services.GetRequiredService<LiveVoice>();
        _voice.Changed += RefreshVoiceMeter;
        _voice.Recognized += OnRecognized;
        _voice.Partial += OnVoicePartial;
        _voice.LocalAsrUnavailable += OnLocalAsrUnavailable;
        _voice.Interrupted += OnVoiceOnset;
        _voice.Failed += OnVoiceFailure;
        _taskAuth = services.GetRequiredService<TaskAuthorizationController>();
        _diagnostics = services.GetService<OurSky.Diagnostics.IDiagnosticSink>();

        _sessions.StateChanged += OnSessionStateChanged;
        _taskAuth.Changed += OnTaskAuthorizationChanged;
        _speech.LocalBargeIn += OnLocalBargeIn;
        _capture.FrameArrived += OnCaptureFrameArrived;
        _capture.CaptureFailed += OnCaptureFailureReported;

        TextCompositionManager.AddPreviewTextInputStartHandler(InputBox, (_, _) => _imeComposing = true);
        TextCompositionManager.AddPreviewTextInputHandler(InputBox, (_, _) => _imeComposing = false);
        TextCompositionManager.AddPreviewTextInputUpdateHandler(InputBox, OnTextInputUpdate);

        Loaded += OnLoaded;
        Closed += OnClosed;
        RenderTaskAuthorization();
        RefreshStatus();
    }

    private void PresentVisionOutcome(VisionTurnOutcome outcome)
    {
        var message = outcome.VisibleText;
        if (outcome.RejectedAsInvalid)
        {
            ClearAnnotations();
        }
        else if (!_suppressPendingAnnotations && outcome.Annotations is { Count: > 0 })
        {
            var current = _capture.TryGetLatestFrame();
            if (outcome.Frame is { } original && current is not null
                && original.SourceVersion == current.SourceVersion
                && (original.FrameId == current.FrameId || AnnotationAnchor.Create(original, outcome.Annotations).Matches(current))
                && _sessions.CurrentSessionId is { } sessionId
                && _sessions.CurrentSource?.Id == original.SourceId)
            {
                var shaped = AnnotationShapes.Apply(outcome.Annotations, AnnotationShapes.FromRequest(_lastUserAsk));
                ShowAnnotations(new AnnotationSet(sessionId, outcome.TurnId, original.SourceId,
                    current.FrameId, shaped), current);
            }
            else
            {
                message += "\n画面已变化，标注未显示。可对当前画面再问一次。";
            }
        }

        RenderPlanPreview(outcome.Plan, outcome.RejectedAsInvalid);
        if (outcome.Plan is not null && !outcome.RejectedAsInvalid) SetDetailsVisible(true);
        ShowMessage(message);
    }

    private void RenderPlanPreview(ActionPlan? plan, bool rejected)
    {
        if (rejected || plan is null)
        {
            PlanPreviewPanel.Visibility = Visibility.Collapsed;
            PlanPreviewText.Text = string.Empty;
            return;
        }

        var sb = new StringBuilder();
        sb.AppendLine($"目标: {plan.Goal}");
        sb.AppendLine($"应用: {plan.TargetApplication}");
        sb.AppendLine($"任务: {plan.TaskId}");
        sb.AppendLine("步骤:");
        foreach (var step in plan.Steps)
        {
            var sens = step.Sensitivity == ActionSensitivity.Sensitive ? " [敏感·须另确认]" : "";
            var payload = string.IsNullOrEmpty(step.InputPayload) ? "" : $" 内容={step.InputPayload}";
            sb.AppendLine(
                $"  {step.StepIndex}. {step.Kind} → {step.TargetDescription}{payload}{sens}");
            sb.AppendLine($"     后果: {step.ExpectedResult}");
        }

        sb.AppendLine();
        sb.Append("模型计划只供查看。可在输入框直接下达打开应用、切换窗口或记事本输入等指令。");
        PlanPreviewText.Text = sb.ToString();
        PlanPreviewPanel.Visibility = Visibility.Visible;
    }

    private void OnTextInputUpdate(object sender, TextCompositionEventArgs e)
    {
        _imeComposing = !string.IsNullOrEmpty(e.TextComposition?.CompositionText);
    }

    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        InitializeLiveSurface();
        InitializeCompanion();

        var hwnd = new WindowInteropHelper(this).Handle;
        WindowCaptureExclusion.TryExcludeFromCapture(hwnd);
        TryRegisterSessionNotification(hwnd);

        var source = PresentationSource.FromVisual(this) as HwndSource;
        source?.AddHook(WndProc);
        _inputGuard = new DesktopInputGuard(hwnd, () => _ = StopSessionAsync(), YieldToMouse);

        _overlayWindow = new AnnotationOverlayWindow();
        _annotationLocator.Attach(_overlayWindow);

        var hotkey = _hotkeys.TryRegisterToggleHotkey(this);
        HotkeyTipText.Text = hotkey.Success
            ? $"快捷键已注册：{hotkey.GestureDisplay}"
            : hotkey.FailureReason ?? "快捷键不可用，请使用窗口按钮。";
        _hotkeys.ToggleRequested += OnToggleRequested;

        _resources.Register("annotations", _ =>
        {
            Dispatcher.Invoke(ClearAnnotations);
            return Task.CompletedTask;
        });
        _resources.Register("capture", async _ =>
        {
            await _capture.StopAsync().ConfigureAwait(false);
        });
        _resources.Register("image-gate", _ =>
        {
            _imageGate.Reset();
            return Task.CompletedTask;
        });
        _resources.Register("speech", async _ =>
        {
            await _speech.ShutdownAsync().ConfigureAwait(false);
        });

        RefreshStatus();
    }

    private void OnSessionStateChanged(object? sender, SessionLifecycleState state)
    {
        // 会话通知可能持有协调器锁。跨线程更新时不阻塞通知线程。
        if (Dispatcher.CheckAccess())
        {
            if (!_closed) RefreshStatus();
        }
        else
        {
            Dispatcher.BeginInvoke(() => { if (!_closed) RefreshStatus(); });
        }
    }

    private void OnCaptureFrameArrived(object? sender, CaptureFrame frame) => Dispatcher.BeginInvoke(() =>
    {
        if (_closed || _sessions.CurrentSource?.Id != frame.SourceId) return;
        var latest = _capture.TryGetLatestFrame();
        if (_lastAnnotations is { } marked
            && (latest is null || marked.SourceId != latest.SourceId
                || (marked.FrameId != latest.FrameId && _anchor?.Matches(latest) != true)))
        {
            ClearAnnotations();
        }
        if (DetailsPanel.Visibility == Visibility.Visible) RefreshStatus();
    });

    private void OnCaptureFailureReported(object? sender, CaptureFailureReason reason)
        => Dispatcher.BeginInvoke(async () =>
        {
            if (_closed || _stopping || _choosingSource || _sessions.State != SessionLifecycleState.Observing) return;
            await HandleObservationFailureAsync(reason);
        });

    private async Task HandleObservationFailureAsync(CaptureFailureReason reason)
    {
        _autoResumeOnUnlock = reason == CaptureFailureReason.SessionLocked;
        _conversation.Clear();
        _timeline.Clear();
        StopVoice();
        CancelDesktop();
        _startingCapture?.Cancel();
        CancelPendingAsk();
        ClearAnnotations();
        OnObservationInvalidated("capture_failed");
        ShowMessage(reason switch
        {
            CaptureFailureReason.SourceClosed => "观察源已关闭，请重新选择画面。",
            CaptureFailureReason.SessionLocked => "锁屏后已暂停观察，解锁后将自动恢复。",
            CaptureFailureReason.SourceMinimized => "观察窗口已最小化。恢复窗口后可以重选。",
            CaptureFailureReason.EmptyOrInvalid => "当前画面不可用，请重选观察源。",
            _ => $"无法继续观察（{reason}）。"
        });
        await _sessions.StopCurrentTurnAsync();
        await _sessions.PauseAsync();
        await _capture.StopAsync();
        await _speech.ShutdownAsync();
        RefreshStatus();
    }

    private async void OnClosed(object? sender, EventArgs e)
    {
        _closed = true;
        _mouse.Changed -= RefreshLiveBar;
        BindCompanionHub(null);
        _conversation.Clear();
        _timeline.Clear();
        _voice.Changed -= RefreshVoiceMeter;
        _voice.Recognized -= OnRecognized;
        _voice.Partial -= OnVoicePartial;
        _voice.LocalAsrUnavailable -= OnLocalAsrUnavailable;
        _voice.Interrupted -= OnVoiceOnset;
        _voice.Failed -= OnVoiceFailure;
        StopVoice();
        _startingCapture?.Cancel();
        CancelDesktop();
        _inputGuard?.Dispose();
        _inputGuard = null;
        CancelPendingAsk();
        _captionTimer.Stop();
        if (_caption?.IsLoaded == true) _caption.CaptionText.Text = string.Empty;
        _caption = null; // 关闭主窗时 WPF 会一并关闭其拥有的字幕窗
        var hwnd = new WindowInteropHelper(this).Handle;
        if (_sessionNotifyRegistered && hwnd != IntPtr.Zero)
        {
            _ = WTSUnRegisterSessionNotification(hwnd);
        }

        _taskAuth.Changed -= OnTaskAuthorizationChanged;
        _speech.LocalBargeIn -= OnLocalBargeIn;
        _sessions.StateChanged -= OnSessionStateChanged;
        _capture.FrameArrived -= OnCaptureFrameArrived;
        _capture.CaptureFailed -= OnCaptureFailureReported;
        _hotkeys.ToggleRequested -= OnToggleRequested;
        _taskAuth.Dispose();

        _hotkeys.Dispose();
        _annotationLocator.Attach(new NullAnnotationOverlay());
        _overlayWindow?.Close();
        try { await _speech.ShutdownAsync(); } catch { /* ignore */ }
        try { await _capture.StopAsync(); } catch { /* ignore */ }
    }

    private void OnToggleRequested(object? sender, EventArgs e)
    {
        if (IsVisible && StartButton.Visibility == Visibility.Visible && IsActive)
        {
            Hide();
        }
        else
        {
            Show();
            Activate();
            InputBox.Focus();
        }
    }

    private void HideButton_OnClick(object sender, RoutedEventArgs e)
    {
        if (HideButton.IsEnabled) Hide();
    }

    private async void StartButton_OnClick(object sender, RoutedEventArgs e)
        => await StartObservationAsync();

    private async void ReselectButton_OnClick(object sender, RoutedEventArgs e)
        => await StartObservationAsync(pick: true);

    private CancellationTokenSource? _startingCapture;
    private SourcePickerWindow? _picker;

    private async Task<bool> StartObservationAsync(bool pick = false, bool forQuestion = false)
    {
        if (_choosingSource || _stopping) return false;
        _choosingSource = true;
        using var starting = new CancellationTokenSource();
        _startingCapture = starting;
        var token = starting.Token;
        try
        {
            CancelDesktop();
            _taskAuth.CancelTask("observation_source_changing");
            CancelPendingAsk();
            ClearAnnotations();
            DismissCaption();
            RenderPlanPreview(null, rejected: false);
            await _capture.StopAsync();
            await _speech.ShutdownAsync();
            token.ThrowIfCancellationRequested();
            await _sessions.StartSelectingSourceAsync(token);
            RefreshStatus();

            var source = ObservationSourceEnumerator.PrimaryDisplay();
            if (pick)
            {
                _picker = new SourcePickerWindow(new WindowInteropHelper(this).Handle)
                {
                    Owner = this,
                    WindowStartupLocation = WindowStartupLocation.CenterScreen
                };
                var chosen = _picker.ShowDialog();
                token.ThrowIfCancellationRequested();
                if (chosen != true || _picker.SelectedSource is not { } selected)
                {
                    await _sessions.EndAsync();
                    ShowMessage("已取消选择画面。");
                    return false;
                }
                source = selected;
            }

            token.ThrowIfCancellationRequested();
            _autoResumeOnUnlock = false;
            await _capture.StartAsync(source, token);
            token.ThrowIfCancellationRequested();
            await _sessions.BeginObservingAsync(source, token);
            token.ThrowIfCancellationRequested();
            SetDetailsVisible(false);
            if (!forQuestion)
            {
                ShowMessage($"正在观察「{source.DisplayName}」。可直接问「屏幕上有什么」。");
                InputBox.Focus();
            }
            return true;
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
            await _capture.StopAsync();
            return false;
        }
        catch (Exception ex)
        {
            await _sessions.EndAsync();
            ShowMessage($"无法开始观察。{ex.Message}");
            return false;
        }
        finally
        {
            _startingCapture = null;
            _picker = null;
            _choosingSource = false;
            RefreshStatus();
        }
    }

    private async void StopButton_OnClick(object sender, RoutedEventArgs e)
        => await StopSessionAsync();

    private async Task StopSessionAsync()
    {
        if (_stopping || _closed) return;
        _stopping = true;
        _autoResumeOnUnlock = false;
        try
        {
            _startingCapture?.Cancel();
            if (_picker?.IsVisible == true) _picker.Close();
            _conversation.Clear();
            _timeline.Clear();
            _sessionUsage.Reset();
            _usageAskedLevel = 0;
            UpdateUsageText();
            StopVoice();
            CancelDesktop();
            CancelPendingAsk();
            _taskAuth.CancelTask("session_stopped");
            DismissCaption();
            ClearAnnotations();
            RenderPlanPreview(null, rejected: false);
            InputBox.Clear();
            await _sessions.EndAsync();
            ShowMessage("会话已停止。");
        }
        finally
        {
            _stopping = false;
            RefreshStatus();
        }
    }

    /// <summary>C-2：会话用量面板；无云端 key（_visionAccess.Enabled=false）时不显示。</summary>
    private void UpdateUsageText()
    {
        if (UsageText is null) return;
        if (!_visionAccess.Enabled)
        {
            UsageText.Visibility = Visibility.Collapsed;
            UsageText.Text = string.Empty;
            return;
        }
        var total = _sessionUsage.TotalTokens;
        var budget = AgentUsagePolicy.BudgetTokens;
        UsageText.Visibility = Visibility.Visible;
        UsageText.Text = budget > 0
            ? $"会话用量：{total} / {budget} tokens（{SessionUsage.PercentOf(total, budget):0.#}% · {_sessionUsage.ModelCalls} 次模型调用）"
            : $"会话用量：{total} tokens（{_sessionUsage.ModelCalls} 次模型调用）";
    }

    private void SettingsButton_OnClick(object sender, RoutedEventArgs e)
    {
        _conversation.Clear();
        StopVoice();
        CancelDesktop();
        CancelPendingAsk();
        RefreshStatus();
        var win = new SettingsWindow(_cloudOptions, _visionAccess, _modelProfiles)
        {
            Owner = this,
            WindowStartupLocation = WindowStartupLocation.CenterScreen
        };
        if (win.ShowDialog() == true)
        {
            RefreshStatus();
            var activeModel = _modelProfiles.Active;
            var modelText = activeModel is null ? "" : $" 当前模型：{activeModel.Name}（{activeModel.Model} · {activeModel.BaseUrl}）";
            ShowMessage((_visionAccess.Enabled ? "已启用 DeepSeek，看屏提问会上传单帧截图。" : "已启用 Windows 本地文字识别。") + modelText);
        }
    }

    private void ShowAnnotations(AnnotationSet annotations, CaptureFrame frame, bool replaceSource = true)
    {
        _lastAnnotations = annotations;
        _anchor = AnnotationAnchor.Create(frame, annotations.Rectangles);
        _overlayWindow?.SetCoordinateTransform(frame.Transform);
        if (_overlayWindow is AnnotationOverlayWindow overlay)
        {
            if (replaceSource) overlay.MergeLayer(new AnnotationLayer(annotations, frame.Transform));
            else overlay.Show(annotations);
        }
        else
        {
            _annotationLocator.Show(annotations);
        }
        RefreshLiveBar();
    }

    private void ClearAnnotations()
    {
        _lastAnnotations = null;
        _anchor = null;
        _annotationLocator.Clear();
        RefreshLiveBar();
    }

    private void ClearAnnotationsFromInput()
    {
        _suppressPendingAnnotations = true;
        ClearAnnotations();
        ShowMessage("已清除屏幕标注。");
    }

    private void ClearAnnotationsButton_OnClick(object sender, RoutedEventArgs e) => ClearAnnotationsFromInput();

    private void DemoAnnotate_OnClick(object sender, RoutedEventArgs e)
    {
        var frame = _capture.TryGetLatestFrame();
        if (_sessions.CurrentSessionId is not { } sessionId || frame is null
            || _sessions.CurrentSource?.Id != frame.SourceId)
        {
            ShowMessage("请选择观察源并等待画面就绪。");
            return;
        }

        var turn = _sessions.CurrentTurnId ?? _sessions.BeginTurn();
        var w = frame.PixelWidth;
        var h = frame.PixelHeight;
        var regions = new AnnotationRect[]
        {
            new("top", "示例 · 顶部", w * .12, h * .14, w * .70, h * .11, AnnotationCoordinateUnit.ImagePixels),
            new("left", "示例 · 左栏", w * .12, h * .31, w * .21, h * .43, AnnotationCoordinateUnit.ImagePixels),
            new("right", "示例 · 正文", w * .38, h * .31, w * .44, h * .43, AnnotationCoordinateUnit.ImagePixels)
        };
        SetDetailsVisible(false);
        ShowAnnotations(new AnnotationSet(sessionId, turn, frame.SourceId, frame.FrameId, regions), frame);
        ShowMessage("已显示三个演示标注。");
    }

    private void SendButton_OnClick(object sender, RoutedEventArgs e) => _ = SubmitTextAsync();

    private void InputBox_OnPreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Enter)
        {
            return;
        }

        if (_imeComposing || e.ImeProcessedKey == Key.Enter)
        {
            return;
        }

        e.Handled = true;
        _ = SubmitTextAsync();
    }

    private async Task SubmitTextAsync(string? voiceText = null)
    {
        var text = (voiceText ?? InputBox.Text).Trim();
        if (voiceText != null)
        {
            // 语音：去口头禅 → 同音/领域词纠错（幂等，LiveVoice 已做一次；此处兜底直接传入的语音文本）。
            text = TranscriptNormalizer.Normalize(AgentTaskPolicy.CleanSpeech(text)).Text;
        }
        if (string.IsNullOrEmpty(text) || _choosingSource || _stopping || _closed)
        {
            return;
        }

        // 边听边做：语音分支先走意图路由（纯词表、无网络），再按策略决定是否取消任务。
        // 关键点：Unclear（没听清/噪声）在任务运行中不取消任务，只放行门控继续执行。
        VoiceTaskAction? voiceAction = null;
        if (voiceText != null)
        {
            var decision = VoiceIntentRouter.ClassifyDecision(text);
            voiceAction = VoiceTaskPolicy.Decide(decision.Kind, _desktopWork is not null);
            switch (voiceAction.Value)
            {
                case VoiceTaskAction.Steer:
                    _steering?.Enqueue(text, AgentSteeringKind.Revision);
                    _v2Gate?.Release();
                    InputBox.Clear();
                    ShowMessage("已收到修改要求，当前任务继续执行。");
                    RefreshStatus();
                    return;
                case VoiceTaskAction.SteerQuestion:
                    _steering?.Enqueue(text, AgentSteeringKind.Question);
                    _v2Gate?.Release();
                    InputBox.Clear();
                    ShowMessage("已收到你的问题，当前任务继续，会在下一轮一并回答。");
                    RefreshStatus();
                    return;
                case VoiceTaskAction.StopPlayback:
                    _voice.StopPlayback();
                    _v2Gate?.Release();
                    DismissCaption();
                    InputBox.Clear();
                    ShowMessage("已停止播报，任务继续。");
                    RefreshStatus();
                    return;
                case VoiceTaskAction.KeepTask:
                    _v2Gate?.Release();
                    InputBox.Clear();
                    ShowMessage(decision.Kind == VoiceIntentKind.Ambiguous ? "没听明白，当前任务继续。" : "没听清，任务继续。");
                    RefreshStatus();
                    return;
                case VoiceTaskAction.Ignore:
                    _v2Gate?.Release();
                    return;
                default:
                    _v2Gate?.Release();
                    break;
            }
        }

        if (voiceText == null) _voice.Interrupt();
        var stopPhrase = AgentInterruptPolicy.IsStop(text);
        // S2-B 打断细化：纯打断语只停播报/面板，不取消任务、不开启新任务。
        if (!stopPhrase && AgentInterruptPolicy.Classify(text) == InterruptKind.BargeIn)
        {
            _voice.StopPlayback();
            DismissCaption();
            InputBox.Clear();
            ShowMessage("已停止播报，任务继续。");
            RefreshStatus();
            return;
        }
        // 执行中改口（1C）：正在跑工具任务且这句话是对当前任务的修订/补充时，不取消任务，直接并入运行中的循环。
        if (voiceAction is null && !stopPhrase && _desktopWork is not null && _steering is not null && AgentRevisionPolicy.IsRevision(text))
        {
            _steering.Enqueue(text);
            InputBox.Clear();
            ShowMessage("已收到修改要求，当前任务继续执行。");
            RefreshStatus();
            return;
        }
        // 陪同指令（清除标注、字幕、切屏、箭头/圈）不取消正在执行的桌面任务；停止口令仍会取消。
        if (stopPhrase || CompanionCommands.Parse(text) is null) CancelDesktop();
        if (stopPhrase)
        {
            await StopSessionAsync();
            return;
        }
        _lastUserAsk = text;
        if (await TryHandleCompanionCommandAsync(text))
            return;

        var toolMode = _visionAccess.Enabled && UseToolAgentV2();
        if (toolMode && AgentTaskPolicy.NeedsTools(text))
        {
            _conversation.CompleteTask();
            CancelPendingAsk();
            await RunModelTaskAsync(text);
            return;
        }
        var readOnly = AgentTaskPolicy.IsReadOnly(text);
        var browserReply = readOnly ? null : BrowserNavigation.BrowserName(text);
        var pendingWebsite = _conversation.Pending is { Original: var originalRequest }
            ? BrowserNavigation.MissingWebsite(originalRequest) : null;
        var preferredBrowser = _conversation.Pending?.Browser ?? _conversation.Pending?.Replies
            .Select(turn => BrowserNavigation.BrowserName(turn.Question)).LastOrDefault(name => name != null);
        var navigation = BrowserNavigation.Parse(text, preferredBrowser ?? pendingWebsite) ?? BrowserNavigation.Search(text);
        if (navigation == null && pendingWebsite != null && BrowserNavigation.ResolveSite(text) is { } suppliedSite)
            navigation = new DesktopCommand(DesktopOperation.Navigate, preferredBrowser ?? pendingWebsite, suppliedSite.AbsoluteUri);
        if (_conversation.Pending is { } pending && browserReply != null)
        {
            var original = BrowserNavigation.Parse(pending.Original, browserReply);
            if (original != null) navigation = original with { AppName = browserReply };
            else
            {
                _conversation.SelectBrowser(browserReply);
                if (pendingWebsite != null)
                {
                    CancelPendingAsk();
                    InputBox.Clear();
                    var question = $"已选 {browserReply}。要打开哪个网站？";
                    _conversation.Remember(text, question);
                    ShowMessage(question);
                    _ = _voice.SpeakAsync(question);
                    RefreshStatus();
                    return;
                }
            }
        }
        if (navigation != null && !readOnly)
        {
            _conversation.CompleteTask();
            await RunDesktopCommandAsync(navigation);
            return;
        }
        if (BrowserNavigation.MissingWebsite(text) is { } chosenBrowser)
        {
            CancelPendingAsk();
            _conversation.CompleteTask();
            var question = $"要用 {chosenBrowser} 打开哪个网站？";
            _conversation.Ask(text, question);
            _conversation.Remember(text, question);
            InputBox.Clear();
            ShowMessage(question);
            _ = _voice.SpeakAsync(question);
            RefreshStatus();
            return;
        }

        if (!readOnly)
        {
            var parsed = DesktopCommandParser.ParseDetailed(text);
            if (parsed.TimedOut)
            {
                // 正则超时不再静默当作“未识别”：显式降级到后面的通用/模型路径，并告知用户。
                ShowMessage("本地指令解析超时，已转为通用处理。");
            }
            if (parsed.Command is { } command &&
                !(_visionAccess.Enabled && command.Operation == DesktopOperation.AppendText &&
                  new[] { "然后", "再帮我", "并保存", "接着" }.Any(text.Contains) && !text.Contains('“') && !text.Contains('「')))
            {
                _conversation.CompleteTask();
                await RunDesktopCommandAsync(command);
                return;
            }
        }

        CancelPendingAsk();
        var intent = VisionAskOrchestrator.ClassifyIntent(text);
        var needsScreen = intent.NeedsScreen;
        var visualOnly = intent.Kind == VisionIntentKind.Locate &&
            !new[] { "点击", "双击", "打开", "按下", "输入", "并", "然后", "帮我点" }.Any(text.Contains);
        if (_visionAccess.Enabled && !readOnly && !ComputerPolicy.ReadOnly(text) && !visualOnly
            && !text.StartsWith("请给出") && !text.StartsWith("列出步骤"))
        {
            await RunModelTaskAsync(text);
            return;
        }
        if (!_visionAccess.Enabled && DesktopCommandParser.IsUnsupportedAction(text))
        {
            InputBox.Clear();
            ShowMessage("未执行。下拉打开设置，启用 DeepSeek 后可规划复杂操作。");
            RefreshStatus();
            return;
        }
        if (!_visionAccess.Enabled && !needsScreen)
        {
            InputBox.Clear();
            ShowMessage("本地支持「打开 QQ」「切换到微信」「最大化记事本」「在记事本输入：你好」「屏幕上有什么」。其他对话可在设置中启用 DeepSeek。");
            RefreshStatus();
            return;
        }
        if (needsScreen && _sessions.State != SessionLifecycleState.Observing && !await StartObservationAsync(forQuestion: true)) return;
        if (!needsScreen && _sessions.State is SessionLifecycleState.NotStarted or SessionLifecycleState.Ended)
            await _sessions.StartTextSessionAsync();

        using var request = new CancellationTokenSource();
        _pendingAsk = request;
        _suppressPendingAnnotations = false;
        try
        {
            _taskAuth.Pause("new_user_turn");
            _speech.StopPlayback();
            InputBox.Clear();
            DismissCaption();
            ClearAnnotations();
            RenderPlanPreview(null, rejected: false);
            ReplyText.Text = "正在分析当前问题…";
            RefreshStatus();

            if (needsScreen)
            {
                for (var i = 0; i < 60 && !_capture.HasValidFrame; i++)
                    await Task.Delay(50, request.Token);
                if (!_capture.HasValidFrame) throw new InvalidOperationException("未能取得当前画面，请检查屏幕采集权限。");
            }
            request.Token.ThrowIfCancellationRequested();
            var outcome = _visionAccess.Enabled
                ? await _visionAsk.AskAsync(text, request.Token)
                : await _reader.ReadAsync(text, _capture.TryGetLatestFrame()
                    ?? throw new InvalidOperationException("画面已失效。"), request.Token);
            if (_pendingAsk != request || !_sessions.IsTurnActive(outcome.TurnId)) return;
            PresentVisionOutcome(outcome);
            _conversation.Remember(text, outcome.VisibleText);

            if (!outcome.RejectedAsInvalid)
            {
                _ = _voice.SpeakAsync(outcome.VisibleText);
            }
        }
        catch (OperationCanceledException) when (request.IsCancellationRequested)
        {
            // 新提问或停止已经接管界面。
        }
        catch (Exception ex)
        {
            if (_pendingAsk == request) ShowMessage($"暂时无法回答。{ex.Message}");
        }
        finally
        {
            if (_pendingAsk == request)
            {
                _pendingAsk = null;
                RefreshStatus();
            }
        }
    }

    private void CancelPendingAsk()
    {
        EndPlanningWatch();
        var request = _pendingAsk;
        _pendingAsk = null;
        request?.Cancel();
    }

    private void RefreshStatus()
    {
        StatusText.Text = _sessions.State switch
        {
            SessionLifecycleState.Observing => "正在观察",
            SessionLifecycleState.TextOnly => "文字对话 · 未看屏",
            SessionLifecycleState.SelectingSource => "选择观察源",
            SessionLifecycleState.Paused => "观察已暂停",
            SessionLifecycleState.Ended => "会话已停止",
            _ => "OurSky"
        };
        var cap = _capture.IsCapturing ? "采集中" : "未采集";
        var valid = _capture.HasValidFrame ? "有效帧" : "无有效帧";
        var stats = _capture.Stats;
        SourceSummary.Text = _capture.IsCapturing ? $"正在观察 · {_sessions.CurrentSource?.DisplayName}"
            : "未看屏 · 直接提问可观察整个主屏幕";
        SourceText.Text =
            $"观察源: {_sessions.CurrentSource?.DisplayName ?? "（无）"} [{cap}/{valid} cap={stats.FramesCaptured} pub={stats.FramesPublished} cloud={_imageGate.CloudImageRequests} exec={_executionCounter.Count}]";
        TurnText.Text = $"轮次: {_sessions.CurrentTurnId?.ToString() ?? "（无）"} / 会话: {_sessions.CurrentSessionId?.ToString() ?? "（无）"}";
        RefreshVoiceMeter();
        PermissionHint.Text = "完全权限已启用：所有步骤（含发送、删除、提交、保存、付款等关键步骤）直接执行，不再手动确认。";
    }

    private IntPtr WndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (_inputGuard?.Handle(msg, wParam, lParam) == true) handled = true;
        if (msg == WmWtsSessionChange)
        {
            var code = wParam.ToInt32();
            if (code == WtsSessionLock)
            {
                CancelDesktop();
                handled = true;
                Dispatcher.InvokeAsync(async () =>
                {
                    if (_closed || _stopping) return;
                    await HandleObservationFailureAsync(CaptureFailureReason.SessionLocked);
                });
            }
            else if (code == WtsSessionUnlock)
            {
                handled = true;
                Dispatcher.Invoke(() =>
                {
                    if (_sessions.State == SessionLifecycleState.Paused && _autoResumeOnUnlock && _sessions.CurrentSource is { } source)
                    {
                        _autoResumeOnUnlock = false;
                        _ = ResumeObservationAfterUnlockAsync(source);
                    }
                    else if (_sessions.State == SessionLifecycleState.Paused)
                        ShowMessage("已解锁，可以重选画面。");
                    RefreshStatus();
                });
            }
        }

        return IntPtr.Zero;
    }

    /// <summary>锁屏解锁后自动恢复同一观察源；失败时保持暂停并提示重选。</summary>
    private async Task ResumeObservationAfterUnlockAsync(ObservationSource source)
    {
        if (_closed || _stopping || _sessions.State != SessionLifecycleState.Paused) return;
        try
        {
            await _capture.StartAsync(source);
            if (_closed || _stopping || _sessions.State != SessionLifecycleState.Paused)
            {
                await _capture.StopAsync();
                return;
            }
            await _sessions.ResumeAsync();
            ShowMessage($"已解锁，自动恢复观察「{source.DisplayName}」。");
        }
        catch (Exception ex)
        {
            _autoResumeOnUnlock = false;
            ShowMessage($"解锁后自动恢复观察失败：{ex.Message}，请重选画面。");
        }
        finally
        {
            if (!_closed) RefreshStatus();
        }
    }

    private void TryRegisterSessionNotification(IntPtr hwnd)
    {
        try
        {
            _sessionNotifyRegistered = WTSRegisterSessionNotification(hwnd, NotifyForThisSession);
        }
        catch
        {
            _sessionNotifyRegistered = false;
        }
    }

    [DllImport("wtsapi32.dll", SetLastError = true)]
    private static extern bool WTSRegisterSessionNotification(IntPtr hWnd, int dwFlags);

    [DllImport("wtsapi32.dll", SetLastError = true)]
    private static extern bool WTSUnRegisterSessionNotification(IntPtr hWnd);
}

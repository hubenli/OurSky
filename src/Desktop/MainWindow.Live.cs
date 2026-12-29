// P2-B2 过渡：旧 v1 执行链已标 [Obsolete]，本版本保留（一个版本后随旧链删除代码与测试）。届时移除本抑制。
#pragma warning disable CS0618
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using OurSky.Automation.Execution;
using OurSky.Sessions;

namespace OurSky.Desktop;

public partial class MainWindow
{
    private readonly DispatcherTimer _captionTimer = new();
    private LiveCaptionWindow? _caption;

    private void InitializeLiveSurface()
    {
        var area = SystemParameters.WorkArea;
        Width = Math.Min(Width, area.Width - 16);
        Left = area.Left + (area.Width - Width) / 2;
        Top = area.Top + 12;
        DetailsScroll.MaxHeight = Math.Max(120, Math.Min(530, area.Bottom - Top - 110));
        _caption = new LiveCaptionWindow { Owner = this };
        _captionTimer.Tick += DismissCaptionOnTimeout;
        IsVisibleChanged += (_, _) =>
        {
            if (!IsVisible) DismissCaption();
        };
    }

    /// <summary>长条浮窗始终置顶（XAML Topmost=True，代码不再临时取消），按住状态区/空白处即可拖动。</summary>
    private void LiveBar_OnMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (e.ButtonState != MouseButtonState.Pressed) return;
        if (IsInteractiveSource(e.OriginalSource)) return;
        try
        {
            // 按钮与输入框自身处理鼠标事件，不会冒泡到这里；其余区域拖动整个浮窗。
            DragMove();
        }
        catch (InvalidOperationException)
        {
            // 鼠标已松开或窗口状态不允许拖动时忽略，不影响点击。
        }
        e.Handled = true;
    }

    private static bool IsInteractiveSource(object? source)
    {
        DependencyObject? current = source as DependencyObject;
        while (current is not null)
        {
            if (current is ButtonBase or TextBoxBase or ComboBox or Thumb or ScrollBar) return true;
            current = current is Visual ? VisualTreeHelper.GetParent(current) : LogicalTreeHelper.GetParent(current);
        }
        return false;
    }

    private void ShowMessage(string message)
    {
        ReplyText.Text = message;
        if (_caption is null || !IsVisible || DetailsPanel.Visibility == Visibility.Visible
            || string.IsNullOrWhiteSpace(message))
        {
            return;
        }

        _caption.CaptionText.Text = message;
        ApplyCaptionStyle();
        if (!_caption.IsVisible) _caption.Show();
        PlaceCaptionWindow();
        if (_captionSettings.Placement == CaptionPlacement.FollowCursor)
            _captionFollowTimer.Start();

        _captionTimer.Stop();
        _captionTimer.Interval = TimeSpan.FromSeconds(Math.Clamp(5 + message.Length / 12.0, 6, 16));
        _captionTimer.Start();
    }

    private void DismissCaptionOnTimeout(object? sender, EventArgs e) => DismissCaption();

    private void DismissCaption()
    {
        _captionTimer.Stop();
        if (_captionSettings.Placement != CaptionPlacement.FollowCursor)
            _captionFollowTimer.Stop();
        if (_caption is null) return;
        _caption.CaptionText.Text = string.Empty;
        if (_caption.IsVisible) _caption.Hide();
    }

    private void RefreshLiveBar()
    {
        if (!Dispatcher.CheckAccess())
        {
            _ = Dispatcher.InvokeAsync(RefreshLiveBar);
            return;
        }
        var observing = _sessions.State == SessionLifecycleState.Observing;
        var paused = _sessions.State == SessionLifecycleState.Paused;
        var hasTask = _taskAuth.State is TaskRunState.AwaitingAuthorization or TaskRunState.Running
            or TaskRunState.AwaitingSensitiveConfirmation or TaskRunState.Paused;
        var canStop = observing || paused || _pendingAsk is not null || hasTask || _desktopWork is not null
            || _choosingSource || _voice.Listening || _conversation.HasTurns;
        _inputGuard?.SetActive(canStop && !_closed && !_stopping);
        StartButton.Visibility = canStop ? Visibility.Collapsed : Visibility.Visible;
        StopButton.Visibility = canStop ? Visibility.Visible : Visibility.Collapsed;
        StartButton.IsEnabled = !_choosingSource && !_stopping;
        ReselectButton.IsEnabled = !_choosingSource && !_stopping;
        StopButton.IsEnabled = !_stopping;
        SendButton.IsEnabled = !_choosingSource && !_stopping;
        HideButton.IsEnabled = !canStop && _hotkeys.LastResult.Success;
        ClearAnnotationsButton.IsEnabled = _annotationLocator.HasMarks || _lastAnnotations is not null
            || _pendingAsk is not null && !_suppressPendingAnnotations;
        ObservationLabel.Text = _stopping ? "停止中" : _approval is not null ? "待允许"
            : _desktopWork is not null ? "执行中" : observing ? (_visionAccess.Enabled ? "云端看屏" : "本地看屏")
            : paused ? "已暂停" : _fullPermission ? "完全权限" : "OurSky";
        if (_fullPermission && observing && !_stopping && _desktopWork is null)
            ObservationLabel.Text += " · 完全权限";
        MicButton.Background = _voice.Listening ? Brushes.SeaGreen : SendButton.Background;
        MicButton.ToolTip = _voice.Listening ? $"关闭麦克风 · {_voice.InputName}" :
            _visionAccess.CanTranscribeInCloud ? "开启连续语音，按句上传音频" : "开启 Windows 本地连续语音";
        if (_voice.Listening && !_stopping && _desktopWork is null)
            ObservationLabel.Text = (observing ? "看屏 · " : "") + _voice.Status + (_fullPermission ? " · 完全权限" : "");
        ObservationDot.Fill = observing ? Brushes.MediumAquamarine : paused ? Brushes.Goldenrod : Brushes.LightSlateGray;
        ObservationIndicator.ToolTip = _sessions.CurrentSource?.DisplayName ?? "尚未开始观察";
        InputHintText.Text = _progress ?? (_pendingAsk is not null ? "正在分析当前问题…" :
            _desktopWork is not null ? "按 Esc 停止" : "输入问题或直接说出任务");
        InputHintText.TextTrimming = TextTrimming.CharacterEllipsis;
        if (_mouse.Paused)
        {
            ObservationLabel.Text = "等你操作";
            ObservationDot.Fill = Brushes.Goldenrod;
            InputHintText.Text = "松开并停稳 1.5 秒后重新核对目标";
        }
        DetailsScroll.MaxHeight = Math.Max(120, Math.Min(530, SystemParameters.WorkArea.Height
            - (DesktopTaskPanel.Visibility == Visibility.Visible ? 350 : 125)));
    }

    private void SetDetailsVisible(bool visible)
    {
        DetailsPanel.Visibility = visible ? Visibility.Visible : Visibility.Collapsed;
        DetailsButton.ToolTip = visible ? "收起会话详情" : "展开会话详情";
        if (visible) DismissCaption();
    }

    private void DetailsButton_OnClick(object sender, RoutedEventArgs e)
        => SetDetailsVisible(DetailsPanel.Visibility != Visibility.Visible);

    private void CloseButton_OnClick(object sender, RoutedEventArgs e) => Close();

    private async void Window_OnPreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Escape || _imeComposing || e.Handled) return;
        e.Handled = true;
        if (StopButton.IsVisible && StopButton.IsEnabled) await StopSessionAsync();
        else SetDetailsVisible(false);
    }
}

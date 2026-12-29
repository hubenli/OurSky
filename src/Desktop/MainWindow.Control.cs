using System.Windows;
using OurSky.Automation.Execution;

namespace OurSky.Desktop;

public partial class MainWindow
{
    private readonly IDesktopController _desktop;
    private readonly MousePriority _mouse;
    private DesktopInputGuard? _inputGuard;
    private CancellationTokenSource? _desktopWork;
    private OurSky.Agent.AgentSteering? _steering;
    private OurSky.Agent.AgentExecutionGate? _v2Gate;
    private TaskCompletionSource<bool>? _approval;
    // 用户要求删除“需要允许”模式；2026-12-28 进一步要求：完全权限下任何关键步骤直接执行，不再手动确认。
    private readonly bool _fullPermission = true;

    private void AllowDesktopButton_OnClick(object sender, RoutedEventArgs e)
        => _approval?.TrySetResult(true);

    private void CancelDesktopButton_OnClick(object sender, RoutedEventArgs e)
    {
        CancelDesktop();
        ShowMessage("已取消本次任务。");
    }

    private void ClearDesktopPreview()
    {
        DesktopTaskPanel.Visibility = Visibility.Collapsed;
        DesktopTaskTitle.Text = DesktopTaskSummary.Text = string.Empty;
        _approval = null;
    }

    private void CancelDesktop()
    {
        var work = _desktopWork;
        if (work is null) return;
        _desktopWork = null;
        _v2Gate?.Release();
        if (!_closed) Topmost = true;
        _progress = null;
        work.Cancel();
        _mouse.Reset();
        _inputGuard?.WatchMouse(false);
        ClearDesktopPreview();
        if (!_closed) RefreshLiveBar();
    }

    internal void YieldToMouse()
    {
        if (_approval is null && (_desktopWork != null || _watchingPlan && _pendingAsk != null))
            _mouse.Notify();
    }

    private async Task RunDesktopCommandAsync(DesktopCommand command)
    {
        CancelPendingAsk();
        CancelDesktop();
        _taskAuth.CancelTask("desktop_command");
        _speech.StopPlayback();
        InputBox.Clear();
        DismissCaption();
        ClearAnnotations();
        RenderPlanPreview(null, false);
        SetDetailsVisible(false);
        using var work = new CancellationTokenSource();
        _desktopWork = work;
        var token = work.Token;
        RefreshStatus();
        try
        {
            await _sessions.StopCurrentTurnAsync();
            token.ThrowIfCancellationRequested();
            if (_inputGuard?.WatchMouse(true) == false)
            {
                ShowMessage("无法检测鼠标接管，已停止操作。");
                return;
            }

            var revision = _mouse.Revision;
            var task = await _desktop.PrepareAsync(command, token);
            token.ThrowIfCancellationRequested();

            ReplyText.Text = "正在" + command.Description;
            RefreshLiveBar();
            // 让确认点击后的真实鼠标/停止消息先被处理。
            await Task.Delay(90, token);
            await _mouse.WaitAsync(token);
            while (revision != _mouse.Revision)
            {
                revision = _mouse.Revision;
                var current = await _desktop.PrepareAsync(command, token);
                await _mouse.WaitAsync(token);
                if (current != task)
                    throw new InvalidOperationException("你操作后目标窗口已变，已停止。请核对后重新下达指令。");
            }
            var result = await _desktop.ExecuteAsync(task, token);
            await _mouse.WaitAsync(token);
            if (!token.IsCancellationRequested)
            {
                _conversation.Remember(_lastUserAsk ?? command.Description, result.Message);
                ShowMessage(result.Message);
                _ = _voice.SpeakAsync(result.Message);
            }
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        catch (Exception ex)
        {
            if (!token.IsCancellationRequested)
            {
                var failure = ex is InvalidOperationException ? ex.Message : $"无法{command.Description}，请检查安装位置和应用权限。";
                _conversation.Remember(_lastUserAsk ?? command.Description, failure);
                ShowMessage(failure);
            }
        }
        finally
        {
            if (_desktopWork == work)
            {
                _desktopWork = null;
                _mouse.Reset();
                _inputGuard?.WatchMouse(false);
                ClearDesktopPreview();
                RefreshStatus();
            }
        }
    }
}

// P2-B2 过渡：旧 v1 执行链已标 [Obsolete]，本版本保留（一个版本后随旧链删除代码与测试）。届时移除本抑制。
#pragma warning disable CS0618
using System.Runtime.ExceptionServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Configuration;
using OurSky.Automation.Execution;
using OurSky.Desktop;
using OurSky.Hosting;
using Xunit;

namespace OurSky.Tests.Unit;

/// <summary>
/// 主窗口真实 XAML/按钮接线测试：不显示窗口、不注册全局热键、不触碰其他应用。
/// 所有动作只落到控制器自建的受控演示窗。
/// </summary>
public class MainWindowAuthorizationTests
{
    private static void RunSta(Action action)
    {
        Exception? failure = null;
        var thread = new Thread(() =>
        {
            try
            {
                action();
            }
            catch (Exception ex)
            {
                failure = ex;
            }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.IsBackground = true;
        thread.Start();
        Assert.True(thread.Join(TimeSpan.FromSeconds(20)), "STA UI test timed out.");
        if (failure is not null) ExceptionDispatchInfo.Capture(failure).Throw();
    }

    private static void Click(Button button)
        => button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent, button));

    private sealed class RecordingDesktop : IDesktopController
    {
        public List<DesktopTask> Calls { get; } = [];
        public TaskCompletionSource<ExecutionResult>? DelayedResult { get; set; }
        public CancellationToken LastToken { get; private set; }
        public Task<DesktopTask> PrepareAsync(DesktopCommand command, CancellationToken token)
            => Task.FromResult(new DesktopTask(command, "demo.exe", null));

        public Task<ExecutionResult> ExecuteAsync(DesktopTask task, CancellationToken token)
        {
            Calls.Add(task);
            LastToken = token;
            return DelayedResult?.Task ?? Task.FromResult(new ExecutionResult(ExecutionOutcomeKind.Succeeded, "已完成测试"));
        }
    }

    private static void WithDesktop(Func<MainWindow, RecordingDesktop, Task> test)
    {
        RunSta(() =>
        {
            var desktop = new RecordingDesktop();
            var services = new ServiceCollection().AddLogging().AddOurSkyCore(new ConfigurationBuilder().Build())
                .AddSingleton<IDesktopController>(desktop).BuildServiceProvider();
            var window = new MainWindow(services);
            var frame = new DispatcherFrame();
            var run = window.Dispatcher.InvokeAsync(async () =>
            {
                try { await test(window, desktop); }
                finally { frame.Continue = false; }
            }).Task.Unwrap();
            Dispatcher.PushFrame(frame);
            try
            {
                run.GetAwaiter().GetResult();
                Assert.False(services.GetRequiredService<OurSky.Capture.IScreenCaptureService>().IsCapturing);
                Assert.Equal(0, services.GetRequiredService<OurSky.Capture.ImageRequestGate>().CloudImageRequests);
            }
            finally
            {
                window.Close();
                services.DisposeAsync().AsTask().GetAwaiter().GetResult();
            }
        });
    }

    private static void Submit(MainWindow w, string text)
    {
        w.InputBox.Text = text;
        Click(w.SendButton);
    }

    private static async Task WaitUntil(Func<bool> condition)
    {
        for (var i = 0; i < 100 && !condition(); i++) await Task.Delay(20);
        Assert.True(condition());
    }

    [Fact]
    public void Desktop_DefaultIsFullPermission_ExecutesWithoutApprovalPanel() => WithDesktop(async (w, desktop) =>
    {
        Assert.Null(w.FindName("AskPermission"));
        Assert.Null(w.FindName("FullPermission"));
        Submit(w, "打开 QQ");
        await WaitUntil(() => w.ReplyText.Text == "已完成测试");
        Assert.Equal(Visibility.Collapsed, w.DesktopTaskPanel.Visibility);
        Assert.Equal("QQ", Assert.Single(desktop.Calls).Command.AppName);

        Submit(w, "打开记事本并输入：只写一次");
        await WaitUntil(() => desktop.Calls.Count == 2);
        Assert.Equal("只写一次", desktop.Calls[1].Command.Text);
        Assert.Equal(Visibility.Collapsed, w.DesktopTaskPanel.Visibility);
    });

    [Fact]
    public void Desktop_CompanionScreenCommand_DoesNotCancelRunningTask() => WithDesktop(async (w, desktop) =>
    {
        // P2-B5：任务执行中收到切屏类陪同指令，不应取消正在执行的桌面任务。
        desktop.DelayedResult = new TaskCompletionSource<ExecutionResult>(TaskCreationOptions.RunContinuationsAsynchronously);
        Submit(w, "打开 QQ");
        await WaitUntil(() => desktop.Calls.Count == 1);
        var beforeToken = desktop.LastToken;

        // 切屏命令（无第二块屏时会返回找不到；关键是不能取消任务）。
        Submit(w, "看上面那个屏幕");
        await Task.Delay(120);
        Assert.False(beforeToken.IsCancellationRequested);
        Assert.Single(desktop.Calls);
        Assert.Equal(Visibility.Collapsed, w.DesktopTaskPanel.Visibility);

        desktop.DelayedResult.TrySetResult(new ExecutionResult(ExecutionOutcomeKind.Succeeded, "已完成测试"));
        desktop.DelayedResult = null;
        await WaitUntil(() => w.ReplyText.Text.Contains("已完成测试", StringComparison.Ordinal));
    });

    [Fact]
    public void BrowserRequest_PreservesChromeAndChatGpt_DirectlyExecutes() => WithDesktop(async (w, desktop) =>
    {
        Submit(w, "在谷歌浏览器打开GPT官网");
        await WaitUntil(() => desktop.Calls.Count == 1);
        var command = Assert.Single(desktop.Calls).Command;
        Assert.Equal(new DesktopCommand(DesktopOperation.Navigate, "Google Chrome", "https://chatgpt.com/"), command);
        Assert.Equal(Visibility.Collapsed, w.DesktopTaskPanel.Visibility);
    });

    [Fact]
    public void BrowserRequest_CombinesShortReplies_ThenClearsPendingBrowser() => WithDesktop(async (w, desktop) =>
    {
        Submit(w, "用浏览器打开");
        Assert.Contains("哪个网站", w.ReplyText.Text);
        Submit(w, "谷歌");
        Assert.Contains("Google Chrome", w.ReplyText.Text);
        Submit(w, "打开GPT");
        await WaitUntil(() => desktop.Calls.Count == 1);
        var command = Assert.Single(desktop.Calls).Command;
        Assert.Equal("https://chatgpt.com/", command.Text);
        Submit(w, "打开 https://example.org/");
        await WaitUntil(() => desktop.Calls.Count == 2);
        Assert.Equal("默认浏览器", desktop.Calls[1].Command.AppName);
    });

    [Fact]
    public void Desktop_StopBeforeDispatchCancelsTask() => WithDesktop(async (w, desktop) =>
    {
        Submit(w, "打开 QQ");
        Click(w.StopButton);
        await Task.Delay(220);
        Assert.Empty(desktop.Calls);
        Assert.Equal(Visibility.Collapsed, w.DesktopTaskPanel.Visibility);
    });

    [Fact]
    public void Desktop_MousePausesAndRestartsIdleTimer_ThenResumesOnce() => WithDesktop(async (w, desktop) =>
    {
        Submit(w, "打开QQ");
        w.YieldToMouse();
        await Task.Delay(500);
        w.YieldToMouse();
        await Task.Delay(1100);
        Assert.Empty(desktop.Calls);
        Assert.Equal("等你操作", w.ObservationLabel.Text);
        await WaitUntil(() => desktop.Calls.Count > 0);
        Assert.Equal("QQ", Assert.Single(desktop.Calls).Command.AppName);
    });

    [Fact]
    public void Desktop_FullPermissionStillBlocksSensitiveCommands() => WithDesktop((w, desktop) =>
    {
        Submit(w, "发送消息");
        Assert.Contains("未执行", w.ReplyText.Text);
        Submit(w, "帮我删除文件");
        Assert.Contains("未执行", w.ReplyText.Text);
        Assert.Empty(desktop.Calls);
        Click(w.ControlledDemoButton);
        Assert.Equal("等待授权", w.TaskStateText.Text);
        Assert.True(w.ApproveTaskButton.IsEnabled);
        Click(w.ApproveTaskButton);
        Assert.Equal("等待敏感确认", w.TaskStateText.Text);
        Assert.True(w.ConfirmSensitiveButton.IsEnabled);
        return Task.CompletedTask;
    });

    [Fact]
    public void CompactBar_ClearCommandStaysLocalBeforeAnObservationStarts()
    {
        RunSta(() =>
        {
            var services = ServiceRegistration.BuildOurSkyServices();
            var window = new MainWindow(services);
            try
            {
                var imageGate = services.GetRequiredService<OurSky.Capture.ImageRequestGate>();
                Assert.Equal(Visibility.Collapsed, window.DetailsPanel.Visibility);
                window.InputBox.Text = "清除屏幕上的标注。";
                Click(window.SendButton);

                Assert.Equal("已清除屏幕标注。", window.ReplyText.Text);
                Assert.Equal(string.Empty, window.InputBox.Text);
                Assert.Equal(0, imageGate.CloudImageRequests);
                Assert.Equal(Visibility.Collapsed, window.DetailsPanel.Visibility);
            }
            finally
            {
                window.Close();
                services.DisposeAsync().AsTask().GetAwaiter().GetResult();
            }
        });
    }

    [Fact]
    public void MainWindowButtons_ApproveThenConfirm_UpdateUiAndSendOnce()
    {
        RunSta(() =>
        {
            var services = ServiceRegistration.BuildOurSkyServices();
            var window = new MainWindow(services);
            try
            {
                var controller = services.GetRequiredService<TaskAuthorizationController>();
                Assert.Equal("未载入", window.TaskStateText.Text);
                Assert.False(window.ApproveTaskButton.IsEnabled);
                Assert.False(window.RejectTaskButton.IsEnabled);
                Assert.False(window.PauseTaskButton.IsEnabled);
                Assert.False(window.ResumeTaskButton.IsEnabled);
                Assert.False(window.CancelTaskButton.IsEnabled);
                Assert.Equal(Visibility.Collapsed, window.SensitivePanel.Visibility);

                Click(window.ControlledDemoButton);
                var demo = controller.ControlledWindow!;
                Assert.Equal(Visibility.Visible, window.DetailsPanel.Visibility);
                Assert.Equal("等待授权", window.TaskStateText.Text);
                Assert.True(window.ApproveTaskButton.IsEnabled);
                Assert.True(window.RejectTaskButton.IsEnabled);
                Assert.True(window.CancelTaskButton.IsEnabled);
                Assert.False(window.PauseTaskButton.IsEnabled);
                Assert.False(window.ResumeTaskButton.IsEnabled);
                Assert.Equal(Visibility.Collapsed, window.SensitivePanel.Visibility);
                Assert.Contains("受控测试窗输入框", window.TaskPlanText.Text);
                Assert.Contains("发送按钮 [敏感", window.TaskPlanText.Text);
                Assert.Equal(string.Empty, demo.InputText);
                Assert.Equal(0, demo.SendCount);

                Click(window.ApproveTaskButton);
                Assert.Equal("等待敏感确认", window.TaskStateText.Text);
                Assert.Equal("周五复核", demo.InputText);
                Assert.Equal("预览: 周五复核", demo.PreviewText);
                Assert.Equal(0, demo.SendCount);
                Assert.Equal(Visibility.Visible, window.SensitivePanel.Visibility);
                Assert.True(window.ConfirmSensitiveButton.IsEnabled);
                Assert.True(window.RejectSensitiveButton.IsEnabled);
                Assert.True(window.PauseTaskButton.IsEnabled);
                Assert.False(window.ApproveTaskButton.IsEnabled);
                Assert.False(window.ResumeTaskButton.IsEnabled);
                Assert.Contains("测试收件人", window.SensitiveSummaryText.Text);
                Assert.Contains("周五复核", window.SensitiveSummaryText.Text);
                Assert.Contains("发送计数 +1", window.SensitiveSummaryText.Text);
                Assert.Contains("exec=2", window.SourceText.Text);
                Assert.Equal("确认发送", window.ConfirmSensitiveButton.Content);

                Click(window.ConfirmSensitiveButton);
                Assert.Equal("已完成", window.TaskStateText.Text);
                Assert.Equal(1, demo.SendCount);
                Assert.Equal(3, controller.ExecutionCount);
                Assert.Equal(Visibility.Collapsed, window.SensitivePanel.Visibility);
                Assert.False(window.ConfirmSensitiveButton.IsEnabled);
                Assert.False(window.ApproveTaskButton.IsEnabled);
                Assert.False(window.ResumeTaskButton.IsEnabled);
                Assert.False(window.CancelTaskButton.IsEnabled);
                Assert.Contains("exec=3", window.SourceText.Text);
                Assert.Contains("已完成", window.TaskFeedbackText.Text);
                Assert.Contains("已核验", window.TaskPlanText.Text);
            }
            finally
            {
                window.Close();
                services.DisposeAsync().AsTask().GetAwaiter().GetResult();
            }
        });
    }

    [Fact]
    public void MainWindowButtons_PauseResume_RejectSensitive_AndRejectPlan_StaySafe()
    {
        RunSta(() =>
        {
            var services = ServiceRegistration.BuildOurSkyServices();
            var window = new MainWindow(services);
            try
            {
                var controller = services.GetRequiredService<TaskAuthorizationController>();
                Click(window.ControlledDemoButton);
                var first = controller.ControlledWindow!;
                Click(window.RejectTaskButton);
                Assert.Equal("已拒绝", window.TaskStateText.Text);
                Assert.Equal(string.Empty, first.InputText);
                Assert.Equal(0, first.SendCount);
                Assert.Equal(0, controller.ExecutionCount);
                Assert.False(window.ApproveTaskButton.IsEnabled);
                Assert.False(window.CancelTaskButton.IsEnabled);

                // 重新载入会新建演示窗；旧任务与旧窗口被替换。
                Click(window.ControlledDemoButton);
                var second = controller.ControlledWindow!;
                Assert.NotSame(first, second);
                Assert.False(first.IsAlive);
                Assert.Equal("等待授权", window.TaskStateText.Text);

                Click(window.ApproveTaskButton);
                Click(window.PauseTaskButton);
                Assert.Equal("已暂停", window.TaskStateText.Text);
                Assert.Equal(Visibility.Collapsed, window.SensitivePanel.Visibility);
                Assert.False(window.ConfirmSensitiveButton.IsEnabled);
                Assert.True(window.ResumeTaskButton.IsEnabled);
                Assert.Equal(0, second.SendCount);

                Click(window.ResumeTaskButton);
                Assert.Equal("等待敏感确认", window.TaskStateText.Text);
                Assert.True(window.ConfirmSensitiveButton.IsEnabled);
                Click(window.RejectSensitiveButton);
                Assert.Equal("已暂停", window.TaskStateText.Text);
                Assert.Equal("周五复核", second.InputText);
                Assert.Equal(0, second.SendCount);
                Assert.Equal(2, controller.DispatchCount);

                Click(window.ResumeTaskButton);
                Assert.Equal("等待敏感确认", window.TaskStateText.Text);
                Click(window.CancelTaskButton);
                Assert.Equal("已取消", window.TaskStateText.Text);
                Assert.Equal(0, second.SendCount);
                Assert.Equal("周五复核", second.InputText); // 取消不回滚已完成内容
                Assert.Contains("不声称回滚", window.TaskFeedbackText.Text);
                Assert.False(window.ConfirmSensitiveButton.IsEnabled);
                Assert.False(window.ApproveTaskButton.IsEnabled);
            }
            finally
            {
                window.Close();
                services.DisposeAsync().AsTask().GetAwaiter().GetResult();
            }
        });
    }

    [Fact]
    public void MainWindowButtons_LocalBargeInQueuedOnDispatcher_Pauses_ThenExplicitResumeClearsSpeechPause()
    {
        RunSta(() =>
        {
            var services = ServiceRegistration.BuildOurSkyServices();
            var window = new MainWindow(services);
            var speech = services.GetRequiredService<OurSky.Speech.SpeechInteractionCoordinator>();
            var vad = services.GetRequiredService<OurSky.Speech.SimulatedVoiceActivityDetector>();
            try
            {
                Assert.True(speech.EnsureMicAsync().GetAwaiter().GetResult().Ok);
                var controller = services.GetRequiredService<TaskAuthorizationController>();
                Click(window.ControlledDemoButton);
                Click(window.ApproveTaskButton);
                Assert.Equal("等待敏感确认", window.TaskStateText.Text);
                Assert.Equal(2, controller.DispatchCount);

                // 模拟 VAD 的本地插话事件走真实的主窗 Dispatcher 回调，而不是直接调用控制器。
                vad.SimulateBargeIn();
                window.Dispatcher.Invoke(() => { }, DispatcherPriority.Background);

                Assert.True(speech.IsDispatchPaused);
                Assert.Equal("已暂停", window.TaskStateText.Text);
                Assert.Equal(Visibility.Collapsed, window.SensitivePanel.Visibility);
                Assert.False(window.ConfirmSensitiveButton.IsEnabled);
                Assert.True(window.ResumeTaskButton.IsEnabled);
                Assert.Equal(2, controller.DispatchCount);
                Assert.Contains("本地插话", window.ReplyText.Text);

                Click(window.ResumeTaskButton);

                Assert.False(speech.IsDispatchPaused);
                Assert.Equal("等待敏感确认", window.TaskStateText.Text);
                Assert.True(window.ConfirmSensitiveButton.IsEnabled);
                Assert.Equal(2, controller.DispatchCount);
                Assert.Equal(0, controller.ControlledWindow!.SendCount);

                Click(window.ConfirmSensitiveButton);
                Assert.Equal("已完成", window.TaskStateText.Text);
                Assert.Equal(1, controller.ControlledWindow!.SendCount);
                Assert.Equal(3, controller.ExecutionCount);
            }
            finally
            {
                speech.ShutdownAsync().GetAwaiter().GetResult();
                window.Close();
                services.DisposeAsync().AsTask().GetAwaiter().GetResult();
            }
        });
    }

    [Fact]
    public void MainWindowButtons_AfterControlledWindowClosed_ConfirmIsSafeAndResumeDisabled()
    {
        RunSta(() =>
        {
            var services = ServiceRegistration.BuildOurSkyServices();
            var window = new MainWindow(services);
            try
            {
                var controller = services.GetRequiredService<TaskAuthorizationController>();
                Click(window.ControlledDemoButton);
                Click(window.ApproveTaskButton);
                var demo = controller.ControlledWindow!;
                Assert.Equal("等待敏感确认", window.TaskStateText.Text);
                demo.Dispose();

                var exception = Record.Exception(() => Click(window.ConfirmSensitiveButton));

                Assert.Null(exception);
                Assert.Equal("已暂停", window.TaskStateText.Text);
                Assert.Contains("受控演示窗已关闭", window.TaskFeedbackText.Text);
                Assert.Equal(Visibility.Collapsed, window.SensitivePanel.Visibility);
                Assert.False(window.ConfirmSensitiveButton.IsEnabled);
                Assert.False(window.ResumeTaskButton.IsEnabled);
                Assert.True(window.CancelTaskButton.IsEnabled);
                Assert.Equal(2, controller.DispatchCount);
                Assert.Equal(2, controller.ExecutionCount);
            }
            finally
            {
                window.Close();
                services.DisposeAsync().AsTask().GetAwaiter().GetResult();
            }
        });
    }
}

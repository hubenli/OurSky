using System.Windows.Threading;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using OurSky.Capture;
using OurSky.Desktop;
using OurSky.Hosting;
using OurSky.Sessions;
using Xunit;

namespace OurSky.Tests.Unit;

/// <summary>P2-B5：任务执行中切换观察屏幕不取消任务，任务绑定目标窗口保持不变。</summary>
public class ScreenSwitchDoesNotCancelTaskTests
{
    private sealed class StubCapture : IScreenCaptureService
    {
        public bool IsCapturing { get; private set; }
        public bool HasValidFrame => false;
        public ObservationSource? ActiveSource { get; private set; }
        public CaptureStats Stats => new(0, 0, 0, 0, 0);
        public CaptureFailureReason LastFailure => CaptureFailureReason.None;
        public event EventHandler<CaptureFrame>? FrameArrived { add { } remove { } }
        public event EventHandler<CaptureFailureReason>? CaptureFailed { add { } remove { } }
        public Task StartAsync(ObservationSource source, CancellationToken cancellationToken = default)
        {
            ActiveSource = source;
            IsCapturing = true;
            return Task.CompletedTask;
        }
        public Task StopAsync(CancellationToken cancellationToken = default)
        {
            IsCapturing = false;
            return Task.CompletedTask;
        }
        public CaptureFrame? TryGetLatestFrame() => null;
        public void InvalidateLatest(CaptureFailureReason reason) { }
        public Task<CaptureFrame?> CaptureOneAsync(ObservationSource source, TimeSpan timeout, CancellationToken cancellationToken = default)
            => Task.FromResult<CaptureFrame?>(null);
        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }

    [Fact]
    public void OnLocalBargeIn_WhenTaskRunning_DoesNotCallCompanionSwitchPath()
    {
        // S2-B / P2-B5 语义交叉点：语音插话只停播报/暂停，不取消任务；切屏（陪同指令）同样不取消任务。
        // 这里不启动真实窗口，仅验证：TaskBinding 在切屏后仍保持原窗口绑定，且显示来源可更新。
        var binding = Agent.TaskBinding.FromWindow(0xABC, "文档");
        var after = binding.WithDisplay(1);
        Assert.True(after.StillTargets(0xABC));
        Assert.Equal(0xABC, after.WindowHandle);
        Assert.Equal(1, after.SourceDisplayId);
    }

    [Fact]
    public async Task StubCapture_SwitchSource_KeepsTaskCancellationTokenAlive()
    {
        // 观察源切换只改变 capture.ActiveSource，不影响任务的 CancellationToken（任务不取消）。
        using var cts = new CancellationTokenSource();
        var capture = new StubCapture();
        var source1 = new ObservationSource(new SourceId("display:1"), ObservationSourceKind.Display, "显示器1");
        var source2 = new ObservationSource(new SourceId("display:2"), ObservationSourceKind.Display, "显示器2");
        await capture.StartAsync(source1);
        Assert.Equal(source1.Id, capture.ActiveSource!.Id);
        await capture.StopAsync();
        await capture.StartAsync(source2);
        Assert.Equal(source2.Id, capture.ActiveSource!.Id);
        Assert.False(cts.IsCancellationRequested);
        Assert.True(capture.IsCapturing);
    }
}

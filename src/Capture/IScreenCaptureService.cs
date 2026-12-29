namespace OurSky.Capture;

using OurSky.Sessions;

/// <summary>Windows.Graphics.Capture 抽象。仅在用户开启会话且选定来源后取帧。</summary>
public interface IScreenCaptureService : IAsyncDisposable
{
    bool IsCapturing { get; }
    bool HasValidFrame { get; }
    ObservationSource? ActiveSource { get; }
    CaptureStats Stats { get; }
    CaptureFailureReason LastFailure { get; }

    Task StartAsync(ObservationSource source, CancellationToken cancellationToken = default);
    Task StopAsync(CancellationToken cancellationToken = default);

    /// <summary>返回最新有效帧；无帧或已失效时为 null。调用方不得持久化像素。</summary>
    CaptureFrame? TryGetLatestFrame();

    /// <summary>源关闭/锁屏/切源时撤下缓存帧，避免冒充当前画面。</summary>
    void InvalidateLatest(CaptureFailureReason reason);

    /// <summary>变化门控的有限帧历史（只保留变化的帧）；默认实现不保存任何帧，避免影响既有测试替身。</summary>
    void Observe(CaptureFrame frame) { }
    IReadOnlyList<CaptureFrame> RecentFrames(int count) => Array.Empty<CaptureFrame>();
    IReadOnlyList<CaptureFrame> FramesBetween(DateTimeOffset from, DateTimeOffset to) => Array.Empty<CaptureFrame>();

    /// <summary>阻塞等待下一帧或超时；用于 C1.4 一帧探测。</summary>
    Task<CaptureFrame?> CaptureOneAsync(ObservationSource source, TimeSpan timeout, CancellationToken cancellationToken = default);

    event EventHandler<CaptureFrame>? FrameArrived;
    event EventHandler<CaptureFailureReason>? CaptureFailed;
}

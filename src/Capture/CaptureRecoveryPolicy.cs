namespace OurSky.Capture;

/// <summary>捕获自愈决策（2026-12-29）：WGC 故障先自动重建，短时间重建过多则切 GDI，源确实不存在才致命。</summary>
internal enum CaptureRecoveryAction
{
    None = 0,
    RebuildWgc = 1,
    UseGdi = 2,
    FatalSourceClosed = 3
}

/// <summary>
/// 纯状态机（不依赖 WGC/时钟），便于单测：
/// - 连续帧错误达到阈值才触发重建；
/// - 恢复窗口内最多重建 MaxWgcRebuilds 次，超出即切 GDI；
/// - 看门狗超过 WatchdogTimeout 无新帧即视为卡死；
/// - 进入 GDI 后间隔 WgcRetryInterval 可再试 WGC。
/// </summary>
internal sealed class CaptureRecoveryPolicy
{
    public static readonly TimeSpan DefaultWatchdogTimeout = TimeSpan.FromSeconds(5);
    public static readonly TimeSpan DefaultRecoveryWindow = TimeSpan.FromMinutes(1);
    public static readonly TimeSpan DefaultWgcRetryInterval = TimeSpan.FromSeconds(30);
    public const int DefaultMaxWgcRebuilds = 3;
    public const int DefaultFrameErrorThreshold = 3;

    private readonly Queue<DateTimeOffset> _wgcRebuilds = new();
    private DateTimeOffset _lastFrameAt;
    private DateTimeOffset? _gdiSince;
    private int _frameErrors;

    public CaptureRecoveryPolicy(
        TimeSpan? watchdogTimeout = null,
        TimeSpan? recoveryWindow = null,
        TimeSpan? wgcRetryInterval = null,
        int maxWgcRebuilds = DefaultMaxWgcRebuilds,
        int frameErrorThreshold = DefaultFrameErrorThreshold)
    {
        WatchdogTimeout = watchdogTimeout ?? DefaultWatchdogTimeout;
        RecoveryWindow = recoveryWindow ?? DefaultRecoveryWindow;
        WgcRetryInterval = wgcRetryInterval ?? DefaultWgcRetryInterval;
        MaxWgcRebuilds = Math.Max(0, maxWgcRebuilds);
        FrameErrorThreshold = Math.Max(1, frameErrorThreshold);
    }

    public TimeSpan WatchdogTimeout { get; }
    public TimeSpan RecoveryWindow { get; }
    public TimeSpan WgcRetryInterval { get; }
    public int MaxWgcRebuilds { get; }
    public int FrameErrorThreshold { get; }
    public int FrameErrors => _frameErrors;

    public void Reset(DateTimeOffset now)
    {
        _lastFrameAt = now;
        _gdiSince = null;
        _frameErrors = 0;
        _wgcRebuilds.Clear();
    }

    /// <summary>拿到一个原始帧（即使内容未变化），刷新看门狗时间。</summary>
    public void NoteFrameSeen(DateTimeOffset now) => _lastFrameAt = now;

    /// <summary>一帧完整处理成功：刷新看门狗并清零连续错误。</summary>
    public void NoteFrameSuccess(DateTimeOffset now)
    {
        _lastFrameAt = now;
        _frameErrors = 0;
    }

    /// <summary>记录一次 WGC 帧处理异常；返回是否达到触发重建/兜底的阈值。</summary>
    public bool NoteWgcError()
    {
        _frameErrors++;
        if (_frameErrors < FrameErrorThreshold) return false;
        _frameErrors = 0;
        return true;
    }

    public bool WatchdogExpired(DateTimeOffset now) => now - _lastFrameAt >= WatchdogTimeout;

    /// <summary>WGC 失效/看门狗到期/连续错误后调用：决定重建 WGC、切 GDI 还是源已不存在。</summary>
    public CaptureRecoveryAction Decide(DateTimeOffset now, bool sourceAlive)
    {
        if (!sourceAlive) return CaptureRecoveryAction.FatalSourceClosed;
        while (_wgcRebuilds.Count > 0 && now - _wgcRebuilds.Peek() > RecoveryWindow)
            _wgcRebuilds.Dequeue();
        if (_wgcRebuilds.Count >= MaxWgcRebuilds) return CaptureRecoveryAction.UseGdi;
        _wgcRebuilds.Enqueue(now);
        return CaptureRecoveryAction.RebuildWgc;
    }

    public void NoteGdiFallback(DateTimeOffset now)
    {
        _gdiSince = now;
        _lastFrameAt = now;
        _frameErrors = 0;
    }

    public void NoteWgcActive() => _gdiSince = null;

    public bool IsGdiFallback => _gdiSince is not null;

    public bool ShouldRetryWgc(DateTimeOffset now)
        => _gdiSince is { } since && now - since >= WgcRetryInterval;
}

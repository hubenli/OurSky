namespace OurSky.Speech;

using Microsoft.Extensions.Logging;

/// <summary>
/// 麦克风会话（T4.1）。默认模拟麦，不打开真实设备、不弹权限窗、不调用付费 ASR。
/// 可模拟「拒绝麦克风」「设备拔出」：此时文字入口仍可用（C4.5）。
/// </summary>
public sealed class MicSession : IAsyncDisposable
{
    private readonly ILogger<MicSession> _logger;
    private readonly object _gate = new();
    private MicSessionState _state = MicSessionState.Idle;
    private CancellationTokenSource? _cts;
    private bool _permissionDenied;
    private bool _devicePresent = true;

    public MicSession(ILogger<MicSession> logger)
    {
        _logger = logger;
    }

    public MicSessionState State
    {
        get { lock (_gate) return _state; }
    }

    public bool IsSimulated { get; private set; } = true;

    /// <summary>成功打开的次数。连续多轮不应重复开麦。</summary>
    public int OpenCount { get; private set; }

    public event EventHandler<MicSessionState>? StateChanged;
    public event EventHandler<CapturedAudioSegment>? SegmentReady;
    public event EventHandler<string>? DeviceEvent;

    /// <summary>模拟用户拒绝麦克风权限。</summary>
    public void SimulatePermissionDenied(bool denied)
    {
        lock (_gate)
        {
            _permissionDenied = denied;
            if (denied && _state != MicSessionState.Idle)
            {
                SetState_NoLock(MicSessionState.Unavailable);
            }
        }

        DeviceEvent?.Invoke(this, denied ? "permission_denied" : "permission_restored");
    }

    /// <summary>模拟设备拔出/插回。</summary>
    public void SimulateDevicePresent(bool present)
    {
        lock (_gate)
        {
            _devicePresent = present;
            if (!present && _state != MicSessionState.Idle)
            {
                SetState_NoLock(MicSessionState.Unavailable);
            }
        }

        DeviceEvent?.Invoke(this, present ? "device_reconnected" : "device_removed");
    }

    /// <summary>
    /// 尝试打开麦克风。失败时文字入口仍可用（C4.5 降级）。
    /// </summary>
    public Task<MicOpenResult> OpenAsync(CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        lock (_gate)
        {
            if (_permissionDenied)
            {
                SetState_NoLock(MicSessionState.Unavailable);
                return Task.FromResult(new MicOpenResult(false, true, "permission_denied"));
            }

            if (!_devicePresent)
            {
                SetState_NoLock(MicSessionState.Unavailable);
                return Task.FromResult(new MicOpenResult(false, true, "device_removed"));
            }

            if (_state is MicSessionState.Open or MicSessionState.Listening)
            {
                return Task.FromResult(new MicOpenResult(true, IsSimulated, "already_open"));
            }

            // 本阶段不枚举真实设备驱动；默认模拟，避免误触系统权限弹窗与付费链路。
            IsSimulated = true;
            _cts = new CancellationTokenSource();
            OpenCount++;
            SetState_NoLock(MicSessionState.Open);
            _logger.LogInformation("MicSession opened in simulated mode (no paid ASR, no device capture).");
            return Task.FromResult(new MicOpenResult(true, Simulated: true, "simulated_no_device"));
        }
    }

    public Task StartListeningAsync(CancellationToken cancellationToken = default)
    {
        lock (_gate)
        {
            if (_state is MicSessionState.Idle or MicSessionState.Unavailable)
            {
                throw new InvalidOperationException("Open the mic session first.");
            }

            SetState_NoLock(MicSessionState.Listening);
        }

        return Task.CompletedTask;
    }

    public Task StopListeningAsync(CancellationToken cancellationToken = default)
    {
        lock (_gate)
        {
            if (_state == MicSessionState.Listening)
            {
                SetState_NoLock(MicSessionState.Open);
            }
        }

        return Task.CompletedTask;
    }

    /// <summary>模拟 VAD 切出的一段内存音频（不落盘）。</summary>
    public void InjectSimulatedSegment(ReadOnlyMemory<byte> pcmOrWav, TimeSpan duration)
    {
        lock (_gate)
        {
            if (_state != MicSessionState.Listening)
            {
                return;
            }
        }

        SegmentReady?.Invoke(this, new CapturedAudioSegment(
            DateTimeOffset.UtcNow,
            duration,
            pcmOrWav,
            IsSimulated: true));
    }

    public Task CloseAsync()
    {
        lock (_gate)
        {
            _cts?.Cancel();
            _cts?.Dispose();
            _cts = null;
            SetState_NoLock(MicSessionState.Idle);
        }

        return Task.CompletedTask;
    }

    public async ValueTask DisposeAsync() => await CloseAsync().ConfigureAwait(false);

    private void SetState_NoLock(MicSessionState state)
    {
        if (_state == state) return;
        _state = state;
        StateChanged?.Invoke(this, state);
    }
}

public enum MicSessionState
{
    Idle = 0,
    Open = 1,
    Listening = 2,
    Unavailable = 3
}

public sealed record MicOpenResult(bool Ok, bool Simulated, string Detail);

public sealed record CapturedAudioSegment(
    DateTimeOffset CapturedAt,
    TimeSpan Duration,
    ReadOnlyMemory<byte> Bytes,
    bool IsSimulated);

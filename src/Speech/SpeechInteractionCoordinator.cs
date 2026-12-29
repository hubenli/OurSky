namespace OurSky.Speech;

using Microsoft.Extensions.Logging;
using OurSky.Sessions;

/// <summary>
/// 语音交互协调：插话暂停派发、文字降级。不接通付费 ASR/TTS。
/// </summary>
public sealed class SpeechInteractionCoordinator
{
    private readonly MicSession _mic;
    private readonly IVoiceActivityDetector _vad;
    private readonly PlaybackController _playback;
    private readonly ISessionCoordinator _sessions;
    private readonly ILogger<SpeechInteractionCoordinator> _logger;
    private int _pausedDispatch;

    public SpeechInteractionCoordinator(
        MicSession mic,
        IVoiceActivityDetector vad,
        PlaybackController playback,
        ISessionCoordinator sessions,
        ILogger<SpeechInteractionCoordinator> logger)
    {
        _mic = mic;
        _vad = vad;
        _playback = playback;
        _sessions = sessions;
        _logger = logger;

        _vad.SpeechStarted += (_, _) => OnLocalSpeechStarted();
    }

    /// <summary>本地 VAD 检测到用户插话、停播与暂停派发之后触发。主窗口据此暂停 P5 任务。</summary>
    public event EventHandler? LocalBargeIn;

    public bool IsDispatchPaused => Volatile.Read(ref _pausedDispatch) != 0;

    public bool TextFallbackAvailable => true;

    public string StatusSummary =>
        $"mic={_mic.State}/sim={_mic.IsSimulated}; playing={_playback.IsPlaying}; paused={IsDispatchPaused}; textFallback=on";

    public async Task<MicOpenResult> EnsureMicAsync(CancellationToken cancellationToken = default)
    {
        var open = await _mic.OpenAsync(cancellationToken).ConfigureAwait(false);
        if (open.Ok)
        {
            await _vad.StartAsync(cancellationToken).ConfigureAwait(false);
            await _mic.StartListeningAsync(cancellationToken).ConfigureAwait(false);
        }

        return open;
    }

    public async Task ShutdownAsync()
    {
        _playback.Stop();
        await _mic.StopListeningAsync().ConfigureAwait(false);
        await _vad.StopAsync().ConfigureAwait(false);
        await _mic.CloseAsync().ConfigureAwait(false);
        Interlocked.Exchange(ref _pausedDispatch, 0);
    }

    /// <summary>播报助手答复（模拟）。</summary>
    public Task SpeakAsync(string text, CancellationToken cancellationToken = default)
        => _playback.StartSimulatedPlaybackAsync(text, cancellationToken);

    public void StopPlayback() => _playback.Stop();

    private void OnLocalSpeechStarted()
    {
        // C4.3：本地检测到插话即暂停派发并停播，早于转写返回
        Interlocked.Exchange(ref _pausedDispatch, 1);
        _playback.BargeInStop();
        _ = _sessions.StopCurrentTurnAsync();
        _logger.LogInformation("Local barge-in: paused dispatch, stopped playback, stopped current turn.");
        LocalBargeIn?.Invoke(this, EventArgs.Empty);
    }

    public void ResumeDispatchAfterUserTurn()
    {
        Interlocked.Exchange(ref _pausedDispatch, 0);
    }
}

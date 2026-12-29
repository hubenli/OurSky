using System.Text;
namespace OurSky.Speech;

using Microsoft.Extensions.Logging;

/// <summary>一帧模拟麦克风音频（20ms 级别）。SpeechText 仅用于模拟识别，代表这一帧承载的话音内容。</summary>
public sealed record SimulatedAudioFrame(
    double Energy,
    TimeSpan Duration,
    string? SpeechText = null,
    bool PlaybackEcho = false);

public enum SpeechTurnSource
{
    Voice = 0,
    Text = 1
}

public sealed record SpeechTurn(
    int Index,
    SpeechTurnSource Source,
    string Text,
    bool IsNegated,
    bool RequestsExecution);

public sealed record BargeInTiming(
    DateTimeOffset SpeechOnset,
    DateTimeOffset Paused,
    DateTimeOffset PlaybackStopped);

/// <summary>
/// P4 连续语音会话（模拟）。
/// - 开麦一次后持续监听，按话尾静音切分，多轮无需重复按键。
/// - 本地检测到插话立即停播并暂停任务派发，丢弃排队旧音频；晚到转写按代数丢弃。
/// - 播报回声不触发自问自答。
/// - 拒绝麦克风、设备拔出、识别断网时文字入口仍可用。
/// 全部为模拟：不访问真实麦克风，不调用付费 ASR/TTS，音频不落盘。
/// </summary>
public sealed class ContinuousSpeechSession
{
    private readonly MicSession _mic;
    private readonly PlaybackController _playback;
    private readonly ILogger _logger;
    private readonly object _gate = new();
    private readonly List<SpeechTurn> _turns = new();
    private readonly List<string> _droppedTranscripts = new();

    private readonly StringBuilder _utterance = new();
    private TimeSpan _speechDuration;
    private TimeSpan _silenceDuration;
    private bool _inSpeech;

    private int _epoch;
    private bool _taskPaused;
    private bool _networkDown;
    private int _pendingSteps;
    private int _dispatchedSteps;

    public ContinuousSpeechSession(MicSession mic, PlaybackController playback, ILogger logger)
    {
        _mic = mic;
        _playback = playback;
        _logger = logger;
    }

    public double SpeechEnergyThreshold { get; init; } = 0.05;
    public TimeSpan EndSilence { get; init; } = TimeSpan.FromMilliseconds(600);
    public TimeSpan MinSpeech { get; init; } = TimeSpan.FromMilliseconds(120);

    /// <summary>原生协议单段上限（模拟值，仅用于分段验证）。</summary>
    public int MaxSegmentChars { get; init; } = 40;

    public bool IsListening => _mic.State == MicSessionState.Listening;
    public int MicOpenCount => _mic.OpenCount;
    public bool TextFallbackAvailable => true;
    public bool IsTaskPaused { get { lock (_gate) return _taskPaused; } }
    public int DispatchedSteps { get { lock (_gate) return _dispatchedSteps; } }
    public int PendingSteps { get { lock (_gate) return _pendingSteps; } }
    public int Epoch { get { lock (_gate) return _epoch; } }
    public string? DegradationReason { get; private set; }
    public BargeInTiming? LastBargeIn { get; private set; }
    public int BargeInCount { get; private set; }
    public int IgnoredEchoFrames { get; private set; }
    public int IgnoredSilenceUtterances { get; private set; }

    public IReadOnlyList<SpeechTurn> Turns { get { lock (_gate) return _turns.ToArray(); } }
    public IReadOnlyList<string> DroppedTranscripts { get { lock (_gate) return _droppedTranscripts.ToArray(); } }

    /// <summary>用户一轮被接受（语音或文字）。</summary>
    public event EventHandler<SpeechTurn>? TurnAccepted;

    /// <summary>本地插话导致任务暂停。P5 执行器订阅此通知。</summary>
    public event EventHandler<BargeInTiming>? TaskPauseNotified;

    public async Task<MicOpenResult> StartAsync(CancellationToken cancellationToken = default)
    {
        var open = await _mic.OpenAsync(cancellationToken).ConfigureAwait(false);
        if (!open.Ok)
        {
            DegradationReason = open.Detail;
            _logger.LogInformation("Speech unavailable ({Detail}); text fallback stays available.", open.Detail);
            return open;
        }

        await _mic.StartListeningAsync(cancellationToken).ConfigureAwait(false);
        DegradationReason = null;
        return open;
    }

    /// <summary>喂入一帧模拟音频。返回本帧切出的完整发言（若有）。</summary>
    public SpeechTurn? PushFrame(SimulatedAudioFrame frame)
    {
        if (!IsListening)
        {
            return null;
        }

        if (frame.PlaybackEcho)
        {
            // 回声处理：助手自己的播报不作为用户发言，也不算插话。
            IgnoredEchoFrames++;
            return null;
        }

        var speaking = frame.Energy >= SpeechEnergyThreshold;
        if (speaking)
        {
            if (!_inSpeech)
            {
                _inSpeech = true;
                _speechDuration = TimeSpan.Zero;
                _silenceDuration = TimeSpan.Zero;
                _utterance.Clear();
                OnSpeechOnset();
            }

            _speechDuration += frame.Duration;
            if (!string.IsNullOrEmpty(frame.SpeechText))
            {
                _utterance.Append(frame.SpeechText);
            }

            return null;
        }

        if (!_inSpeech)
        {
            return null;
        }

        _silenceDuration += frame.Duration;
        if (_silenceDuration < EndSilence)
        {
            return null;
        }

        _inSpeech = false;
        var text = _utterance.ToString().Trim();
        var dur = _speechDuration;
        _utterance.Clear();

        if (dur < MinSpeech || text.Length == 0)
        {
            IgnoredSilenceUtterances++;
            return null;
        }

        if (_networkDown)
        {
            DegradationReason = "recognition_network_failure";
            return null;
        }

        return AcceptVoiceTurn(text);
    }

    private void OnSpeechOnset()
    {
        if (!_playback.IsPlaying)
        {
            return;
        }

        var onset = DateTimeOffset.UtcNow;
        // C4.3：本地插话即停播、暂停派发，早于任何转写返回。
        _playback.BargeInStop();
        var stopped = DateTimeOffset.UtcNow;
        BargeInTiming timing;
        lock (_gate)
        {
            _taskPaused = true;
            _epoch++;
            timing = new BargeInTiming(onset, DateTimeOffset.UtcNow, stopped);
            LastBargeIn = timing;
        }

        BargeInCount++;
        _logger.LogInformation("Local barge-in: playback stopped and task paused before transcription.");
        TaskPauseNotified?.Invoke(this, timing);
    }

    private SpeechTurn AcceptVoiceTurn(string text)
    {
        SpeechTurn turn;
        lock (_gate)
        {
            turn = MakeTurn(_turns.Count + 1, SpeechTurnSource.Voice, text);
            _turns.Add(turn);
        }

        TurnAccepted?.Invoke(this, turn);
        return turn;
    }

    /// <summary>开始识别一段发言时取得的代数；结果回来时交给 <see cref="DeliverTranscript"/>。</summary>
    public int BeginTranscription() => Epoch;

    /// <summary>识别结果返回。若期间发生插话或代数不符，丢弃并返回 false。</summary>
    public bool DeliverTranscript(int epoch, string text)
    {
        lock (_gate)
        {
            if (epoch != _epoch || _taskPaused)
            {
                _droppedTranscripts.Add(text);
                return false;
            }
        }

        if (string.IsNullOrWhiteSpace(text))
        {
            return false;
        }

        AcceptVoiceTurn(text.Trim());
        return true;
    }

    /// <summary>晚到的助手答复/音频：暂停期间或代数过期时不得播放，也不得恢复任务。</summary>
    public bool DeliverLateReplyAudio(int epoch, int playbackGeneration, ReadOnlyMemory<byte> audio)
    {
        lock (_gate)
        {
            if (_taskPaused || epoch != _epoch)
            {
                return false;
            }
        }

        return _playback.EnqueueChunk(playbackGeneration, audio);
    }

    /// <summary>模拟任务队列：登记待执行步骤。</summary>
    public void QueueTaskSteps(int count)
    {
        lock (_gate) _pendingSteps += count;
    }

    /// <summary>模拟派发一步。暂停或无待执行步骤时返回 false。</summary>
    public bool TryDispatchStep()
    {
        lock (_gate)
        {
            if (_taskPaused || _pendingSteps <= 0)
            {
                return false;
            }

            _pendingSteps--;
            _dispatchedSteps++;
            return true;
        }
    }

    /// <summary>只有用户明确继续才恢复派发；旧答复不会自动恢复。</summary>
    public void ResumeByUser()
    {
        lock (_gate)
        {
            _taskPaused = false;
            _epoch++;
        }
    }

    public void SetNetworkDown(bool down)
    {
        _networkDown = down;
        DegradationReason = down ? "recognition_network_failure" : null;
    }

    /// <summary>文字入口：任何降级状态下都可用。</summary>
    public SpeechTurn SubmitText(string text)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            throw new ArgumentException("Text is required.", nameof(text));
        }

        SpeechTurn turn;
        lock (_gate)
        {
            turn = MakeTurn(_turns.Count + 1, SpeechTurnSource.Text, text.Trim());
            _turns.Add(turn);
        }

        TurnAccepted?.Invoke(this, turn);
        return turn;
    }

    /// <summary>长发言分段：每段不超过上限，保持顺序（C4.4）。</summary>
    public IReadOnlyList<(int Index, string Text)> SplitForProtocol(string utterance)
    {
        var parts = new List<(int, string)>();
        for (int i = 0, idx = 0; i < utterance.Length; i += MaxSegmentChars, idx++)
        {
            parts.Add((idx, utterance.Substring(i, Math.Min(MaxSegmentChars, utterance.Length - i))));
        }

        return parts;
    }

    /// <summary>分片结果乱序到达时按原顺序还原。</summary>
    public static string ReassembleSegments(IEnumerable<(int Index, string Text)> segments)
        => string.Concat(segments.OrderBy(s => s.Index).Select(s => s.Text));

    private static SpeechTurn MakeTurn(int index, SpeechTurnSource source, string text)
    {
        var negated = IsNegated(text);
        var asksAction = ContainsAny(text, "发送", "删除", "点击", "执行", "提交");
        return new SpeechTurn(index, source, text, negated, RequestsExecution: asksAction && !negated);
    }

    public static bool IsNegated(string text)
        => ContainsAny(text, "不要", "别", "不用", "不必", "先不", "取消");

    private static bool ContainsAny(string text, params string[] needles)
        => needles.Any(n => text.Contains(n, StringComparison.Ordinal));
}

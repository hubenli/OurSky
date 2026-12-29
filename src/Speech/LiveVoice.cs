using System.IO;
using System.Net.Http;
using NAudio.CoreAudioApi;
using NAudio.Wave;
using OurSky.Configuration;

namespace OurSky.Speech;

internal sealed class LiveVoice(ISpeechRecognitionClient asr, ISpeechSynthesisClient tts, VisionAccess access) : IDisposable
{
    private IWaveIn? _device;
    private MMDevice? _endpoint;
    private CancellationTokenSource? _recognizing, _speaking;
    private volatile bool _playing;
    private string _lastRead = "";
    private long _echoUntil;
    public bool Listening => _device != null;
    public string Status { get; private set; } = "未开麦";
    public string InputName { get; private set; } = "";
    public double InputLevel { get; private set; }
    public bool ReceivingAudio { get; private set; }
    public string? FallbackMessage { get; private set; }
    public event Action? Changed;
    public event Action? Interrupted;
    public event Action<string>? Recognized;
    /// <summary>S2-A：说话中的前缀识别结果（预览用，不作为命令执行）。</summary>
    public event Action<string>? Partial;
    public event Action<string>? Failed;
    /// <summary>本地中文识别因阈值被判空（不可用）时触发一次；上层据此只提示一次，不反复弹。</summary>
    public event Action<string>? LocalAsrUnavailable;
    private readonly LocalAsrAvailability.Once _localAsrUnavailableOnce = new();

    public const string StreamingEnv = "OURSKY_VOICE_STREAMING";
    /// <summary>准流式前缀识别间隔（第 43 轮：800ms → 600ms，缩短停止/打断的提前响应等待）。</summary>
    public const int PartialIntervalMs = 600;

    /// <summary>环境变量是否显式开启准流式（兼容既有开关语义）。</summary>
    internal static bool StreamingEnabled => ParseStreamingOverride() == true;

    /// <summary>null=未设置（自动）；true=显式开；false=显式关（0/false/其它未知值）。</summary>
    internal static bool? ParseStreamingOverride()
    {
        var raw = Environment.GetEnvironmentVariable(StreamingEnv)?.Trim();
        if (string.IsNullOrEmpty(raw)) return null;
        return raw is "1" or "true" or "TRUE" or "on" or "ON" or "yes" or "Yes";
    }

    /// <summary>
    /// 第 43 轮：未显式设置时，云端 ASR 可用即启用准流式（Partial 预览 + 停止/打断提前响应）；
    /// 本地识别不可用时仍默认不开。显式 0/false 始终关闭。
    /// </summary>
    internal static bool ShouldStream(bool cloudAvailable)
        => ParseStreamingOverride() ?? cloudAvailable;

    public void Start()
    {
        if (Listening) return;
        var ui = SynchronizationContext.Current ?? throw new InvalidOperationException("请在主窗口中开启麦克风。");
        var (endpoint, device) = WindowsMicrophone.Open(access.MicrophoneId);
        _endpoint = endpoint;
        InputName = endpoint.FriendlyName;
        FallbackMessage = access.CloudVoice && !access.CanTranscribeInCloud ? "云端语音缺少密钥，使用本地识别。" : null;
        var frames = new PcmFrames();
        var segmenter = new VoiceSegmenter();
        var streaming = ShouldStream(access.CanTranscribeInCloud)
            ? new StreamingTranscriber((wav, ct) => RecognizeAsync(wav, ct), TimeSpan.FromMilliseconds(PartialIntervalMs))
            : null;
        var nextPartial = 0L;
        var nextMeter = 0L;
        var level = 0d;
        void Post(Action action) => ui.Post(_ => { if (_device == device) action(); }, null);
        void OnFrame(ReadOnlySpan<byte> frame)
        {
            var wasSpeaking = segmenter.Speaking;
            var wav = segmenter.Push(frame, _playing, out var onset);
            level = Math.Max(level, Math.Clamp((segmenter.LevelDb + 65) / 50, 0, 1));
            if (onset)
            {
                streaming?.Begin();
                nextPartial = 0;
                Post(Onset);
            }
            if (streaming is not null && segmenter.Speaking && !_playing)
            {
                var now = Environment.TickCount64;
                if (now >= nextPartial)
                {
                    nextPartial = now + PartialIntervalMs;
                    var task = streaming.Push(segmenter.SnapshotPcm(), speaking: true, CancellationToken.None);
                    _ = task.ContinueWith(t =>
                    {
                        if (t.Status == TaskStatus.RanToCompletion && t.Result is { IsFinal: false } partial)
                        {
                            var heard = TranscriptNormalizer.Normalize(partial.Text).Text;
                            if (heard.Length > 0) Post(() => Partial?.Invoke(heard));
                        }
                    }, TaskScheduler.Default);
                }
            }
            if (wav is not null) Post(() => _ = TranscribeAsync(wav));
            else if (wasSpeaking && !segmenter.Speaking) Post(() => SetStatus("聆听中"));
            if (Environment.TickCount64 >= nextMeter)
            {
                var peak = level;
                level = 0;
                nextMeter = Environment.TickCount64 + 160;
                Post(() =>
                {
                    InputLevel = peak;
                    ReceivingAudio = true;
                    if (Status == "等待麦克风") SetStatus("聆听中");
                    else Changed?.Invoke();
                });
            }
        }
        device.DataAvailable += (_, e) => frames.Push(e.Buffer.AsSpan(0, e.BytesRecorded), OnFrame);
        device.RecordingStopped += (_, e) => Post(() =>
        {
            Stop();
            var detail = e.Exception == null ? "录音设备已断开" : DescribeCaptureError(e.Exception);
            Failed?.Invoke(detail);
        });
        _device = device;
        try
        {
            device.StartRecording();
            SetStatus("等待麦克风");
            _ = CheckInputStartedAsync(device);
        }
        catch { Stop(); throw; }
    }

    private async Task CheckInputStartedAsync(IWaveIn device)
    {
        await Task.Delay(3000);
        if (_device == device && !ReceivingAudio)
            Failed?.Invoke("已连接麦克风但未收到音频。请检查物理静音、Windows 麦克风权限和所选输入设备。");
    }

    private void Onset()
    {
        Interrupt();
        SetStatus("正在听");
        Interrupted?.Invoke();
    }

    public void Interrupt()
    {
        _recognizing?.Cancel();
        _recognizing = null;
        StopPlayback();
        if (Listening) SetStatus("聆听中");
    }

    public void Stop()
    {
        var device = _device;
        _device = null;
        var endpoint = _endpoint;
        _endpoint = null;
        Interrupt();
        _lastRead = "";
        if (device is not null)
        {
            try { device.StopRecording(); } catch (Exception) { /* 设备可能已拔出 */ }
            device.Dispose();
        }
        endpoint?.Dispose();
        InputLevel = 0;
        ReceivingAudio = false;
        InputName = "";
        FallbackMessage = null;
        SetStatus("未开麦");
    }

    private async Task TranscribeAsync(byte[] wav)
    {
        if (wav.Length == 0)
        {
            SetStatus("聆听中");
            Failed?.Invoke("发言超过 90 秒，未执行，请分段重说。");
            return;
        }
        _recognizing?.Cancel();
        using var work = _recognizing = new CancellationTokenSource();
        SetStatus("识别中");
        try
        {
            var raw = await RecognizeAsync(wav, work.Token);
            if (work.IsCancellationRequested || !Listening) return;
            if (string.IsNullOrWhiteSpace(raw))
            {
                // 本地中文识别已确认不可用（阈值判空）时，不再反复提示“没听清”，避免误导用户重复说话。
                if (!_localAsrUnavailableOnce.Fired) Failed?.Invoke("没听清，请再说一次。");
                return;
            }
            if (Environment.TickCount64 < _echoUntil && LooksLikeEcho(raw, _lastRead)) return;
            // 第 43 轮：同音纠错/去语气词后再交给上层（意图路由和执行文本同一份）。
            var text = TranscriptNormalizer.Normalize(raw).Text;
            if (string.IsNullOrWhiteSpace(text)) return;
            _recognizing = null;
            SetStatus("聆听中");
            Recognized?.Invoke(text);
        }
        catch (OperationCanceledException) when (work.IsCancellationRequested) { }
        catch (Exception ex)
        {
            if (!work.IsCancellationRequested)
                Failed?.Invoke(ex is InvalidOperationException ? ex.Message : "语音识别失败，请检查服务或本地语音组件。");
        }
        finally
        {
            if (_recognizing == work) { _recognizing = null; SetStatus("聆听中"); }
        }
    }

    private async Task<string> RecognizeAsync(byte[] wav, CancellationToken token)
    {
        if (access.CanTranscribeInCloud)
        {
            try
            {
                using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
                timeout.CancelAfter(TimeSpan.FromSeconds(12));
                return await asr.TranscribeAsync(wav, timeout.Token);
            }
            catch (Exception ex) when (!token.IsCancellationRequested && IsServiceError(ex))
            {
                FallbackMessage = CloudFailure(ex, "识别");
                SetStatus("本地识别中");
            }
        }
        return await Task.Run(() => RecognizeLocal(wav, token), token);
    }

    /// <summary>
    /// 本地识别；当识别器给出了文本但被阈值拒绝时，触发一次 LocalAsrUnavailable（只一次），
    /// 让用户知道不是自己没说话/没权限，而是本地中文识别不可用。
    /// </summary>
    private string RecognizeLocal(byte[] wav, CancellationToken token)
    {
        var detail = WindowsVoice.RecognizeDetailed(wav, token);
        if (detail.Accepted) return detail.Text;
        var message = LocalAsrAvailability.Describe(detail);
        if (message is not null && _localAsrUnavailableOnce.TryFire())
        {
            LocalAsrUnavailable?.Invoke(message);
        }
        return "";
    }

    private async Task<byte[]> SynthesizeAsync(string phrase, CancellationToken token)
    {
        if (access.CloudVoice)
        {
            try
            {
                using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
                timeout.CancelAfter(TimeSpan.FromSeconds(12));
                return (await tts.SynthesizeAsync(phrase, timeout.Token)).ToArray();
            }
            catch (Exception ex) when (!token.IsCancellationRequested && IsServiceError(ex))
            {
                FallbackMessage = CloudFailure(ex, "播报");
                SetStatus("准备本地播报");
            }
        }
        return await Task.Run(() => WindowsVoice.Synthesize(phrase, token), token);
    }

    private static bool IsServiceError(Exception ex) =>
        ex is HttpRequestException or OperationCanceledException or InvalidOperationException or IOException
            or System.Text.Json.JsonException or UriFormatException or FormatException;

    private static string CloudFailure(Exception ex, string stage) => ex switch
    {
        InvalidOperationException => $"{ex.Message} 尝试本地{stage}。",
        OperationCanceledException => $"云端{stage}超时，尝试本地{stage}。",
        _ => $"云端{stage}连接或响应异常，尝试本地{stage}。"
    };

    internal static string DescribeCaptureError(Exception ex) => unchecked((uint)ex.HResult) switch
    {
        0x80070005 => "麦克风访问被拒绝。请在 Windows 麦克风隐私设置中允许桌面应用访问。",
        0x80070490 => "找不到所选麦克风。请连接设备或在设置中选择其他输入设备。",
        0x88890004 => "麦克风已断开或被禁用，请重新选择输入设备。",
        0x8889000A => "麦克风被其他应用独占，请关闭该应用的独占录音。",
        0x88890008 => "输入设备不支持当前录音格式，请在设置中选择其他麦克风。",
        _ => ex is InvalidOperationException ? ex.Message : $"无法录音（0x{ex.HResult:X8}），请检查输入设备和 Windows 麦克风权限。"
    };

    internal static bool LooksLikeEcho(string text, string spoken)
    {
        static string Clean(string s) => new(s.Where(char.IsLetterOrDigit).Select(char.ToLowerInvariant).ToArray());
        var heard = Clean(text);
        var said = Clean(spoken);
        if (heard.Length < 2 || said.Length < 2) return false;
        if (said.Contains(heard, StringComparison.Ordinal) || heard.Contains(said, StringComparison.Ordinal)) return true;
        // 第 43 轮：ASR 把播报内容听错/漏字时不要求逐字包含；二元组 Dice 相似度 ≥ 0.5 也判为回声。
        var heardBigrams = new HashSet<string>();
        var saidBigrams = new HashSet<string>();
        for (var i = 0; i < heard.Length - 1; i++) heardBigrams.Add(heard.Substring(i, 2));
        for (var i = 0; i < said.Length - 1; i++) saidBigrams.Add(said.Substring(i, 2));
        var overlap = heardBigrams.Count(b => saidBigrams.Contains(b));
        return overlap > 0 && 2.0 * overlap / (heardBigrams.Count + saidBigrams.Count) >= 0.5;
    }

    public async Task SpeakAsync(string text)
    {
        if (!Listening || !access.ReadAloud || string.IsNullOrWhiteSpace(text)) return;
        StopPlayback();
        using var work = _speaking = new CancellationTokenSource();
        try
        {
            SetStatus("准备播报");
            var phrase = text.Length > 800 ? text[..800] : text;
            var bytes = await SynthesizeAsync(phrase, work.Token);
            work.Token.ThrowIfCancellationRequested();
            using var input = new MemoryStream(bytes);
            using var reader = new WaveFileReader(input);
            using var player = new WaveOutEvent { DesiredLatency = 100 };
            var finished = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            player.PlaybackStopped += (_, e) =>
            {
                if (e.Exception is null) finished.TrySetResult();
                else finished.TrySetException(e.Exception);
            };
            player.Init(reader);
            _lastRead = phrase;
            _echoUntil = long.MaxValue;
            _playing = true;
            SetStatus("播报中");
            player.Play();
            using var stop = work.Token.Register(player.Stop);
            await finished.Task.WaitAsync(work.Token);
        }
        catch (OperationCanceledException) when (work.IsCancellationRequested) { }
        catch (Exception ex)
        {
            if (!work.IsCancellationRequested)
                Failed?.Invoke(ex is InvalidOperationException ? ex.Message : "播报失败，请检查输出设备或语音服务。");
        }
        finally
        {
            if (_speaking == work)
            {
                _speaking = null;
                _playing = false;
                _echoUntil = Environment.TickCount64 + 2500;
                SetStatus(Listening ? "聆听中" : "未开麦");
            }
        }
    }

    public void StopPlayback()
    {
        _speaking?.Cancel();
        _speaking = null;
        _playing = false;
        _echoUntil = Environment.TickCount64 + 2500;
    }

    private void SetStatus(string status) { Status = status; Changed?.Invoke(); }
    public void Dispose() => Stop();
}

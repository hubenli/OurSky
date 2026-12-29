namespace OurSky.Speech;

using OurSky.Configuration;

public sealed record ProtocolRecord(
    string RecognitionProtocol,
    string SynthesisProtocol,
    string Scenario,
    bool Success,
    string Detail,
    bool Simulated = true);

/// <summary>
/// 模拟语音协议端点。原生与兼容协议各自独立；失败时不自动切换到另一厂商。
/// 不发网、不读取密钥。
/// </summary>
public sealed class SimulatedSpeechEndpoint
{
    private readonly SpeechProtocolKind _kind;
    private readonly bool _isRecognition;

    public SimulatedSpeechEndpoint(SpeechProtocolKind kind, bool isRecognition)
    {
        _kind = kind;
        _isRecognition = isRecognition;
    }

    public SpeechProtocolKind Kind => _kind;
    public int Calls { get; private set; }

    /// <summary>注入失败：network / stream_broken / malformed。</summary>
    public string? FailWith { get; set; }

    public Task<string> TranscribeAsync(IReadOnlyList<ReadOnlyMemory<byte>> orderedSegments, string simulatedUtterance)
    {
        if (!_isRecognition) throw new InvalidOperationException("Not a recognition endpoint.");
        Calls++;
        if (FailWith is not null)
        {
            throw new SpeechProtocolException(FailWith);
        }

        // 原生：完整内存话段；兼容：同样按段提交。模拟下直接还原文本。
        _ = orderedSegments;
        return Task.FromResult(simulatedUtterance);
    }

    public Task<IReadOnlyList<ReadOnlyMemory<byte>>> SynthesizeAsync(string text, int chunkCount = 3)
    {
        if (_isRecognition) throw new InvalidOperationException("Not a synthesis endpoint.");
        Calls++;
        if (FailWith is not null)
        {
            throw new SpeechProtocolException(FailWith);
        }

        var chunks = new List<ReadOnlyMemory<byte>>();
        for (var i = 0; i < chunkCount; i++)
        {
            chunks.Add(new byte[] { (byte)i });
        }

        _ = text;
        return Task.FromResult<IReadOnlyList<ReadOnlyMemory<byte>>>(chunks);
    }
}

public sealed class SpeechProtocolException : Exception
{
    public SpeechProtocolException(string reason) : base(reason) { }
}

/// <summary>
/// 语音协议组合验证（C4.2 / C4.5 的模拟版）。记录成功、失败与显式切换。
/// 结果只代表模拟端点，不代表真实 DeepSeek 或兼容服务。
/// </summary>
public sealed class SimulatedSpeechProtocolLab
{
    private readonly List<ProtocolRecord> _records = new();

    public SpeechProtocolKind Recognition { get; private set; } = SpeechProtocolKind.DeepSeekNative;
    public SpeechProtocolKind Synthesis { get; private set; } = SpeechProtocolKind.DeepSeekNative;

    public SimulatedSpeechEndpoint NativeAsr { get; } = new(SpeechProtocolKind.DeepSeekNative, true);
    public SimulatedSpeechEndpoint CompatibleAsr { get; } = new(SpeechProtocolKind.OpenAiCompatible, true);
    public SimulatedSpeechEndpoint NativeTts { get; } = new(SpeechProtocolKind.DeepSeekNative, false);
    public SimulatedSpeechEndpoint CompatibleTts { get; } = new(SpeechProtocolKind.OpenAiCompatible, false);

    public IReadOnlyList<ProtocolRecord> Records => _records.ToArray();

    private SimulatedSpeechEndpoint Asr => Recognition == SpeechProtocolKind.DeepSeekNative ? NativeAsr : CompatibleAsr;
    private SimulatedSpeechEndpoint Tts => Synthesis == SpeechProtocolKind.DeepSeekNative ? NativeTts : CompatibleTts;

    /// <summary>显式切换。失败不会触发自动切换。</summary>
    public void Switch(SpeechProtocolKind? recognition = null, SpeechProtocolKind? synthesis = null)
    {
        var before = $"{Recognition}/{Synthesis}";
        if (recognition is not null) Recognition = recognition.Value;
        if (synthesis is not null) Synthesis = synthesis.Value;
        _records.Add(new ProtocolRecord(Recognition.ToString(), Synthesis.ToString(), "switch", true, $"{before} -> {Recognition}/{Synthesis}"));
    }

    public async Task<bool> RunRoundAsync(string utterance, string scenario = "round")
    {
        var asr = Asr;
        var tts = Tts;
        try
        {
            var text = await asr.TranscribeAsync(new[] { ReadOnlyMemory<byte>.Empty }, utterance).ConfigureAwait(false);
            var chunks = await tts.SynthesizeAsync("答复：" + text).ConfigureAwait(false);
            var ordered = chunks.Count > 0;
            _records.Add(new ProtocolRecord(Recognition.ToString(), Synthesis.ToString(), scenario, ordered, $"segments={chunks.Count}; ordered={ordered}"));
            return ordered;
        }
        catch (SpeechProtocolException ex)
        {
            // 不自动转到其他厂商
            _records.Add(new ProtocolRecord(Recognition.ToString(), Synthesis.ToString(), scenario, false, ex.Message + "; no_auto_switch"));
            return false;
        }
    }
}

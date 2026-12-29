namespace OurSky.Speech;

/// <summary>语音识别：完整片段提交，未完句不执行。</summary>
public interface ISpeechRecognitionClient
{
    Task<string> TranscribeAsync(ReadOnlyMemory<byte> wavBytes, CancellationToken cancellationToken = default);
}

/// <summary>语音合成：按轮次播放，打断后丢弃旧块。</summary>
public interface ISpeechSynthesisClient
{
    Task<ReadOnlyMemory<byte>> SynthesizeAsync(string text, CancellationToken cancellationToken = default);
}

/// <summary>本地语音活动检测：话音起点直接通知协调模块。</summary>
public interface IVoiceActivityDetector
{
    event EventHandler? SpeechStarted;
    bool IsSpeaking { get; }
    Task StartAsync(CancellationToken cancellationToken = default);
    Task StopAsync(CancellationToken cancellationToken = default);
}

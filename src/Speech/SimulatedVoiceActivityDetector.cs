namespace OurSky.Speech;

using Microsoft.Extensions.Logging;

/// <summary>
/// 本地 VAD/断句的可测试替身。不访问麦克风硬件；由测试或上层注入语音起点。
/// </summary>
public sealed class SimulatedVoiceActivityDetector : IVoiceActivityDetector
{
    private readonly ILogger<SimulatedVoiceActivityDetector> _logger;
    private bool _running;
    private bool _speaking;

    public SimulatedVoiceActivityDetector(ILogger<SimulatedVoiceActivityDetector> logger)
    {
        _logger = logger;
    }

    public event EventHandler? SpeechStarted;
    public bool IsSpeaking => _speaking;

    public Task StartAsync(CancellationToken cancellationToken = default)
    {
        _running = true;
        _logger.LogInformation("Simulated VAD started.");
        return Task.CompletedTask;
    }

    public Task StopAsync(CancellationToken cancellationToken = default)
    {
        _running = false;
        _speaking = false;
        return Task.CompletedTask;
    }

    /// <summary>注入本地插话起点（C4.3：早于转写返回）。</summary>
    public void SimulateBargeIn()
    {
        if (!_running) return;
        _speaking = true;
        SpeechStarted?.Invoke(this, EventArgs.Empty);
    }

    public void SimulateSpeechEnded()
    {
        _speaking = false;
    }
}

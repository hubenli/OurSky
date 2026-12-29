namespace OurSky.Speech;

/// <summary>
/// S2-A 准流式转写（对标 Skydive 生态「边说边识别」）：
/// 在用户仍在说话时，按固定间隔把「当前已捕获的整段 PCM」交给识别器，先产出前缀文本（Partial）；
/// 说完后（静音结束）再用最终整句（Final）确认。识别器仍可以是批处理实现（本地 Windows 识别/云端 ASR），
/// 因此是「准流式」而不是逐字流式。
/// 约束：
/// - 只在说话中发 Partial，最多每 Interval 一次，且音频没有增长就不重复发；
/// - 说话结束的 Final 使用完整音频，且丢弃正在进行的旧 Partial（代次保护）；
/// - Partial 结果通过回调交付，调用方可用它先展示字幕；失败不结束会话。
/// </summary>
internal sealed class StreamingTranscriber
{
    private readonly Func<byte[], CancellationToken, Task<string>> _recognize;
    private readonly TimeSpan _interval;
    private readonly object _gate = new();
    private byte[]? _pendingAudio;
    private long _generation;
    private int _partialInFlight;
    private long _partials, _finals, _dropped;
    private long _lastPartialTicks;

    public StreamingTranscriber(Func<byte[], CancellationToken, Task<string>> recognize, TimeSpan? interval = null)
    {
        _recognize = recognize;
        _interval = interval is { } t && t > TimeSpan.Zero ? t : TimeSpan.FromMilliseconds(800);
    }

    public long Partials => Interlocked.Read(ref _partials);
    public long Finals => Interlocked.Read(ref _finals);
    public long DroppedPartials => Interlocked.Read(ref _dropped);

    /// <summary>开始一次新的发言：提升代次（旧 Partial 作废），清空已发音频记录。</summary>
    public void Begin()
    {
        lock (_gate)
        {
            _pendingAudio = null;
            _generation++;
        }
    }

    /// <summary>
    /// 由采集侧在每帧或每段更新时调用。<paramref name="pcm"/> 为当前发言已捕获的完整 PCM（不含 WAV 头）。
    /// <paramref name="speaking"/> 为 true 表示还在说；false 表示已静音结束，需要 Final。
    /// 返回需要等待的任务：结束时（speaking=false）返回 Final 结果，说话中返回本次是否发送了 Partial 的那次任务（可能为 null）。
    /// </summary>
    public Task<StreamingTranscript?> Push(byte[] pcm, bool speaking, CancellationToken token)
    {
        if (pcm.Length == 0) return Task.FromResult<StreamingTranscript?>(null);
        if (!speaking)
        {
            long generation;
            lock (_gate) { generation = _generation; _pendingAudio = null; _generation++; }
            return FinalAsync(pcm, generation, token);
        }

        long now = Environment.TickCount64;
        if (now - Interlocked.Read(ref _lastPartialTicks) < (long)_interval.TotalMilliseconds) return Task.FromResult<StreamingTranscript?>(null);
        if (Interlocked.CompareExchange(ref _partialInFlight, 1, 0) != 0) return Task.FromResult<StreamingTranscript?>(null);
        long gen;
        lock (_gate)
        {
            if (_pendingAudio is not null && _pendingAudio.Length == pcm.Length)
            {
                Interlocked.Exchange(ref _partialInFlight, 0);
                return Task.FromResult<StreamingTranscript?>(null);
            }
            _pendingAudio = pcm;
            gen = _generation;
        }
        Interlocked.Exchange(ref _lastPartialTicks, now);
        return PartialAsync(pcm, gen, token);
    }

    private async Task<StreamingTranscript?> PartialAsync(byte[] pcm, long generation, CancellationToken token)
    {
        try
        {
            var wav = VoiceSegmenter.ToWave(pcm);
            var text = await _recognize(wav, token).ConfigureAwait(false);
            Interlocked.Exchange(ref _partialInFlight, 0);
            if (string.IsNullOrWhiteSpace(text)) return null;
            long current;
            lock (_gate) current = _generation;
            if (current != generation) { Interlocked.Increment(ref _dropped); return null; }
            Interlocked.Increment(ref _partials);
            return new StreamingTranscript(text.Trim(), IsFinal: false);
        }
        catch (OperationCanceledException) { Interlocked.Exchange(ref _partialInFlight, 0); throw; }
        catch (Exception)
        {
            Interlocked.Exchange(ref _partialInFlight, 0);
            return null; // 中途识别失败不影响最终识别
        }
    }

    private async Task<StreamingTranscript?> FinalAsync(byte[] pcm, long generation, CancellationToken token)
    {
        var wav = VoiceSegmenter.ToWave(pcm);
        var text = await _recognize(wav, token).ConfigureAwait(false);
        if (string.IsNullOrWhiteSpace(text)) return null;
        Interlocked.Increment(ref _finals);
        return new StreamingTranscript(text.Trim(), IsFinal: true);
    }
}

/// <summary>一次准流式识别结果。IsFinal=false 是说话中的前缀大意，true 是说完后的整句。</summary>
internal sealed record StreamingTranscript(string Text, bool IsFinal);

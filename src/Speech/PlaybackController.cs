namespace OurSky.Speech;

using Microsoft.Extensions.Logging;

/// <summary>
/// 播报控制：本地插话即停播，丢弃旧音频块（T4.3 / C4.3）。不调用付费 TTS。
/// 音频块带代数；插话后代数提升，旧代数的块即使晚到也不会被播放。
/// </summary>
public sealed class PlaybackController
{
    private readonly ILogger<PlaybackController> _logger;
    private readonly object _gate = new();
    private readonly Queue<(int Generation, ReadOnlyMemory<byte> Audio)> _pending = new();
    private readonly List<int> _playedChunkGenerations = new();
    private int _generation;
    private bool _playing;
    private int _droppedLateChunks;
    private CancellationTokenSource? _playCts;

    public PlaybackController(ILogger<PlaybackController> logger)
    {
        _logger = logger;
    }

    public bool IsPlaying
    {
        get { lock (_gate) return _playing; }
    }

    public int Generation
    {
        get { lock (_gate) return _generation; }
    }

    public int DroppedLateChunks
    {
        get { lock (_gate) return _droppedLateChunks; }
    }

    public int PendingChunks
    {
        get { lock (_gate) return _pending.Count; }
    }

    /// <summary>实际「播出」的块所属代数（模拟，不出声）。</summary>
    public IReadOnlyList<int> PlayedChunkGenerations
    {
        get { lock (_gate) return _playedChunkGenerations.ToArray(); }
    }

    public event EventHandler? PlaybackStopped;

    /// <summary>开始「模拟播报」。真实扬声器输出留待设备可用时再接。</summary>
    public Task StartSimulatedPlaybackAsync(string text, CancellationToken cancellationToken = default)
    {
        CancellationTokenSource cts;
        int gen;
        lock (_gate)
        {
            _playCts?.Cancel();
            _playCts?.Dispose();
            _playCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            cts = _playCts;
            _generation++;
            gen = _generation;
            _playing = true;
            _pending.Clear();
        }

        _logger.LogInformation("Simulated playback start gen={Gen} len={Len}", gen, text.Length);
        return Task.Run(async () =>
        {
            try
            {
                // 不实际出声；用短延迟模拟播放窗口，便于打断测试。
                await Task.Delay(TimeSpan.FromSeconds(2), cts.Token).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                // barge-in or stop
            }
            finally
            {
                lock (_gate)
                {
                    if (_generation == gen)
                    {
                        _playing = false;
                    }
                }

                PlaybackStopped?.Invoke(this, EventArgs.Empty);
            }
        }, CancellationToken.None);
    }

    /// <summary>开始按块播报，返回本次播报代数。块由 <see cref="EnqueueChunk"/> 送达。</summary>
    public int BeginChunkedPlayback()
    {
        lock (_gate)
        {
            _playCts?.Cancel();
            _generation++;
            _playing = true;
            _pending.Clear();
            return _generation;
        }
    }

    /// <summary>送达一个合成音频块。代数过期或已停播则丢弃并返回 false。</summary>
    public bool EnqueueChunk(int generation, ReadOnlyMemory<byte> audio)
    {
        lock (_gate)
        {
            if (!_playing || generation != _generation)
            {
                _droppedLateChunks++;
                return false;
            }

            _pending.Enqueue((generation, audio));
            return true;
        }
    }

    /// <summary>播放下一个排队块（模拟）。返回是否播出。</summary>
    public bool PlayNextChunk()
    {
        lock (_gate)
        {
            while (_pending.Count > 0)
            {
                var (gen, _) = _pending.Dequeue();
                if (!_playing || gen != _generation)
                {
                    _droppedLateChunks++;
                    continue;
                }

                _playedChunkGenerations.Add(gen);
                return true;
            }

            return false;
        }
    }

    public void FinishPlayback()
    {
        lock (_gate)
        {
            _playing = false;
            _pending.Clear();
        }
    }

    /// <summary>本地插话：立即停播并提升代数，使迟到音频无效。</summary>
    public void BargeInStop()
    {
        lock (_gate)
        {
            _generation++;
            _playing = false;
            _droppedLateChunks += _pending.Count;
            _pending.Clear();
            _playCts?.Cancel();
        }

        _logger.LogInformation("Barge-in stop; stale audio discarded.");
        PlaybackStopped?.Invoke(this, EventArgs.Empty);
    }

    public void Stop()
    {
        BargeInStop();
    }
}

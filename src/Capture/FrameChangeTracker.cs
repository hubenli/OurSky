namespace OurSky.Capture;

/// <summary>本地变化检测与重复变化合并（T2.2）。只保留最新有效帧供消费者取用。</summary>
public sealed class FrameChangeTracker
{
    private readonly object _gate = new();
    private CaptureFrame? _latest;
    private ulong _lastChecksum;
    private bool _hasChecksum;
    private long _framesCaptured;
    private long _framesPublished;
    private long _changesDetected;
    private long _changesCoalesced;
    private long _framesDiscardedStale;
    private int _pendingChanges;

    public CaptureStats Snapshot()
    {
        lock (_gate)
        {
            return new CaptureStats(_framesCaptured, _framesPublished, _changesDetected, _changesCoalesced, _framesDiscardedStale);
        }
    }

    public CaptureFrame? Latest
    {
        get { lock (_gate) return _latest; }
    }

    public bool HasValidFrame
    {
        get { lock (_gate) return _latest is not null; }
    }

    /// <summary>摄入新帧。若与上一帧校验和相同则合并（不计发布）。返回是否应对外发布。</summary>
    public bool Ingest(CaptureFrame frame, out CaptureFrame publish)
    {
        lock (_gate)
        {
            _framesCaptured++;
            var checksum = ComputeChecksum(frame.BgraPixels.Span, frame.PixelWidth, frame.PixelHeight);
            var previous = _latest;
            var changed = previous is null || !_hasChecksum || checksum != _lastChecksum
                || previous.Transform != frame.Transform
                || previous.SourceId != frame.SourceId || previous.SourceVersion != frame.SourceVersion;
            if (!changed)
            {
                _changesCoalesced++;
                // 同一画面可以刷新采集时间，但保留已发布的标注版本。
                publish = frame with { FrameId = previous!.FrameId };
                _latest = publish;
                return false;
            }

            if (_pendingChanges > 0)
            {
                _changesCoalesced += _pendingChanges;
                _pendingChanges = 0;
            }

            _hasChecksum = true;
            _lastChecksum = checksum;
            _changesDetected++;
            _latest = frame;
            _framesPublished++;
            publish = frame;
            return true;
        }
    }

    /// <summary>源失效/锁屏时撤下最新帧，避免黑屏或缓存冒充当前画面（C2.3）。保留计数。</summary>
    public void InvalidateLatest()
    {
        lock (_gate)
        {
            if (_latest is not null)
            {
                _framesDiscardedStale++;
            }

            _latest = null;
            _hasChecksum = false;
            _lastChecksum = 0;
            _pendingChanges = 0;
        }
    }

    public void NoteStaleDiscard()
    {
        lock (_gate) _framesDiscardedStale++;
    }

    public void NoteCoalescedBurst(int count)
    {
        if (count <= 0) return;
        lock (_gate)
        {
            _pendingChanges += count;
        }
    }

    public void Reset()
    {
        lock (_gate)
        {
            _latest = null;
            _hasChecksum = false;
            _lastChecksum = 0;
            _pendingChanges = 0;
            _framesCaptured = 0;
            _framesPublished = 0;
            _changesDetected = 0;
            _changesCoalesced = 0;
            _framesDiscardedStale = 0;
        }
    }

    /// <summary>稀疏采样 FNV-1a，避免每帧全图扫描过慢。</summary>
    internal static ulong ComputeChecksum(ReadOnlySpan<byte> bgra, int width, int height)
    {
        if (bgra.IsEmpty || width <= 0 || height <= 0)
        {
            return 0;
        }

        ulong hash = 14695981039346656037UL;
        var stride = width * 4;
        var stepY = Math.Clamp(height / 32, 1, 8);
        var stepX = 4 * Math.Clamp(width / 32, 1, 8);
        for (var y = 0; y < height; y += stepY)
        {
            var row = y * stride;
            for (var x = 0; x + 3 < stride; x += stepX)
            {
                var i = row + x;
                if ((uint)i + 3 >= (uint)bgra.Length) break;
                hash ^= bgra[i];
                hash *= 1099511628211UL;
                hash ^= bgra[i + 1];
                hash *= 1099511628211UL;
                hash ^= bgra[i + 2];
                hash *= 1099511628211UL;
            }
        }

        hash ^= (ulong)width;
        hash *= 1099511628211UL;
        hash ^= (ulong)height;
        hash *= 1099511628211UL;
        return hash;
    }
}

using OurSky.Sessions;

namespace OurSky.Capture;

/// <summary>
/// 变化门控的有限帧历史（对标 Skydive/Freefall 的「连续屏幕」）：只保存变化帧，
/// 按最大帧数与最大生存时间淘汰，供看屏问答、动作核验与「刚才画面」回溯使用。
/// 只保存在内存，不落盘；截图像素不进入审计与返回历史。
/// </summary>
public sealed class FrameHistory
{
    private readonly object _gate = new();
    private readonly LinkedList<Entry> _entries = new();
    private readonly int _maxFrames;
    private readonly TimeSpan _maxAge;
    private long _ingested;
    private long _evicted;
    private long _droppedNotNewer;

    private sealed record Entry(CaptureFrame Frame, long Sequence);

    public FrameHistory(int maxFrames = 12, TimeSpan? maxAge = null)
    {
        _maxFrames = Math.Max(1, maxFrames);
        _maxAge = maxAge ?? TimeSpan.FromSeconds(60);
    }

    public int Count { get { lock (_gate) return _entries.Count; } }
    public long Ingested { get { lock (_gate) return _ingested; } }
    public long Evicted { get { lock (_gate) return _evicted; } }

    /// <summary>最近一帧（最新变化帧）；没有时返回 null。</summary>
    public CaptureFrame? Latest
    {
        get { lock (_gate) return _entries.Last?.Value.Frame; }
    }

    /// <summary>摄入一帧。仅当来源版本/来源/帧号比最新帧更新时接受。</summary>
    public bool Ingest(CaptureFrame frame)
    {
        lock (_gate)
        {
            var last = _entries.Last?.Value.Frame;
            if (last is not null && last.SourceVersion == frame.SourceVersion && last.SourceId == frame.SourceId
                && frame.FrameId <= last.FrameId)
            {
                _droppedNotNewer++;
                return false;
            }

            _ingested++;
            _entries.AddLast(new Entry(frame, _ingested));
            var cutoff = DateTimeOffset.UtcNow - _maxAge;
            while (_entries.Count > 0 && (_entries.First!.Value.Frame.CapturedAt < cutoff || _entries.Count > _maxFrames))
            {
                _entries.RemoveFirst();
                _evicted++;
            }
            return true;
        }
    }

    /// <summary>按时间范围取帧（含两端，按时间升序），用于回溯「刚才的画面」。</summary>
    public IReadOnlyList<CaptureFrame> Between(DateTimeOffset from, DateTimeOffset to)
    {
        lock (_gate)
            return _entries.Select(e => e.Frame).Where(f => f.CapturedAt >= from && f.CapturedAt <= to).ToArray();
    }

    /// <summary>最近一次被淘汰或跳过的帧数。</summary>
    public long DroppedNotNewer { get { lock (_gate) return _droppedNotNewer; } }

    /// <summary>取最近 N 帧（按时间升序）。</summary>
    public IReadOnlyList<CaptureFrame> Recent(int count)
    {
        lock (_gate)
            return _entries.Select(e => e.Frame).TakeLast(Math.Max(0, count)).ToArray();
    }

    /// <summary>来源切换或采集失效时清空并返回清掉的帧数。</summary>
    public int Clear()
    {
        lock (_gate)
        {
            var n = _entries.Count;
            _entries.Clear();
            _evicted += n;
            return n;
        }
    }
}

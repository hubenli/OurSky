namespace OurSky.Agent;

/// <summary>
/// 有界 CDP 事件缓冲（E-08 / P1-B3）：`SendCoreAsync` 等回复时收到的非本请求消息（CDP 事件）
/// 不再静默丢弃，而是放入这个有界队列；可按需 Drain 供诊断/事件轮询。
/// 单条超长截断到 <paramref name="maxEntryChars"/>，总数超限丢最早。
/// </summary>
internal sealed class BoundedEventBuffer(int maxEntries = 256, int maxEntryChars = 4096)
{
    private readonly LinkedList<string> _entries = new();
    private readonly int _maxEntries = Math.Max(1, maxEntries);
    private readonly int _maxEntryChars = Math.Max(1, maxEntryChars);

    public int Count { get { lock (_entries) return _entries.Count; } }

    /// <summary>入队；返回 true 表示触发过丢弃（总数超限）。</summary>
    public bool Add(string raw)
    {
        var value = raw ?? "";
        if (value.Length > _maxEntryChars) value = value[.._maxEntryChars];
        lock (_entries)
        {
            _entries.AddLast(value);
            var dropped = false;
            while (_entries.Count > _maxEntries)
            {
                _entries.RemoveFirst();
                dropped = true;
            }
            return dropped;
        }
    }

    /// <summary>取出全部并清空（按入队顺序）。</summary>
    public string[] Drain()
    {
        lock (_entries)
        {
            var all = _entries.ToArray();
            _entries.Clear();
            return all;
        }
    }

    /// <summary>只读预览（不清空）。</summary>
    public string[] Snapshot()
    {
        lock (_entries) return _entries.ToArray();
    }

    public void Clear()
    {
        lock (_entries) _entries.Clear();
    }
}

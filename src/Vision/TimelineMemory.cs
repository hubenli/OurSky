using System.Text.RegularExpressions;
using System.IO;

namespace OurSky.Vision;

/// <summary>
/// S3-A 时间线记忆（跨应用、仅内存）：
/// 把「某时刻在某应用里看到/操作了什么」按时间窗口记录下来，支持「刚才那个表格里的数」这类回溯。
/// 与 <see cref="ConversationContext"/> 不同：它按应用与时间索引，不参与模型对话历史本身。
/// 约束：只在内存；按时间窗（默认 10 分钟）与条数上限（默认 500）淘汰；写入时按脱敏规则清洗；
/// 不保存截图/音频原始字节（只保存文字摘要与可选画面帧号）。
/// </summary>
internal sealed partial class TimelineMemory
{
    internal sealed record MemoryEntry(
        DateTimeOffset At,
        string App,
        string Summary,
        long? FrameId = null,
        string? SourceId = null,
        string Kind = "observation");

    private readonly object _gate = new();
    private readonly LinkedList<MemoryEntry> _entries = new();
    private readonly TimeSpan _retain;
    private readonly int _maxEntries;
    private long _added, _evicted;

    public TimelineMemory(TimeSpan? retain = null, int maxEntries = 500)
    {
        _retain = retain is { } t && t > TimeSpan.Zero ? t : TimeSpan.FromMinutes(10);
        _maxEntries = Math.Max(1, maxEntries);
    }

    public int Count { get { lock (_gate) return _entries.Count; } }
    public long Added { get { lock (_gate) return _added; } }
    public long Evicted { get { lock (_gate) return _evicted; } }
    public TimeSpan Retain { get { return _retain; } }

    /// <summary>记录一条；Summary 会被脱敏与截断（最多 200 字），空内容忽略。</summary>
    public bool Add(string app, string summary, long? frameId = null, string? sourceId = null, string kind = "observation",
        DateTimeOffset? at = null)
    {
        if (string.IsNullOrWhiteSpace(summary)) return false;
        var entry = new MemoryEntry(at ?? DateTimeOffset.UtcNow, (app ?? "").Trim(),
            Limit(ConversationContext.Redact(summary.Trim()), 200), frameId, sourceId, string.IsNullOrWhiteSpace(kind) ? "observation" : kind);
        lock (_gate)
        {
            _entries.AddLast(entry);
            _added++;
            Prune(DateTimeOffset.UtcNow);
            return true;
        }
    }

    /// <summary>按时间窗取条目（含两端，按时间升序），用于「刚才」「最近 2 分钟」这类回溯。</summary>
    public IReadOnlyList<MemoryEntry> Since(DateTimeOffset from, DateTimeOffset? to = null)
    {
        var end = to ?? DateTimeOffset.UtcNow;
        lock (_gate) return _entries.Where(e => e.At >= from && e.At <= end).ToArray();
    }

    /// <summary>最近 N 条（按时间升序）。</summary>
    public IReadOnlyList<MemoryEntry> Recent(int count)
    {
        lock (_gate) return _entries.TakeLast(Math.Max(0, count)).ToArray();
    }

    /// <summary>按应用过滤（不区分大小写，可带 .exe/路径）。</summary>
    public IReadOnlyList<MemoryEntry> ByApp(string app, int max = 20)
    {
        var key = NormalizeApp(app);
        lock (_gate)
            return _entries.Where(e => NormalizeApp(e.App) == key).TakeLast(Math.Max(0, max)).ToArray();
    }

    /// <summary>在时间窗内做大小写不敏感的子串搜索；命中返回原文条目（按时间升序）。</summary>
    public IReadOnlyList<MemoryEntry> Search(string text, TimeSpan? within = null, int max = 20)
    {
        if (string.IsNullOrWhiteSpace(text)) return Array.Empty<MemoryEntry>();
        var from = DateTimeOffset.UtcNow - (within is { } w && w > TimeSpan.Zero ? w : _retain);
        lock (_gate)
            return _entries.Where(e => e.At >= from && e.Summary.Contains(text.Trim(), StringComparison.OrdinalIgnoreCase))
                .TakeLast(Math.Max(0, max)).ToArray();
    }

    /// <summary>把条目压成给模型/界面的一行；时间取本地 HH:mm:ss。</summary>
    public static string Describe(MemoryEntry entry)
        => $"[{entry.At.ToLocalTime():HH:mm:ss}] {(entry.App.Length == 0 ? "—" : entry.App)}：{entry.Summary}";

    public void Clear()
    {
        lock (_gate) _entries.Clear();
    }

    private void Prune(DateTimeOffset now)
    {
        var cutoff = now - _retain;
        while (_entries.Count > 0 && (_entries.First!.Value.At < cutoff || _entries.Count > _maxEntries))
        {
            _entries.RemoveFirst();
            _evicted++;
        }
    }

    private static string Limit(string value, int max) => value.Length <= max ? value : value[..max] + "…";

    private static string NormalizeApp(string? app)
    {
        if (string.IsNullOrWhiteSpace(app)) return "";
        var value = app.Trim().Trim('"');
        try { value = Path.GetFileName(value); } catch { }
        if (value.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)) value = value[..^4];
        return value.ToLowerInvariant();
    }
}

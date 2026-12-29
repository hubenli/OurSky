using OurSky.Vision;
using Xunit;

namespace OurSky.Tests.Unit;

/// <summary>S3-A：时间线记忆（仅内存、按时间窗/条数淘汰、脱敏、按应用与关键词回溯）。</summary>
public class TimelineMemoryTests
{
    [Fact]
    public void Add_StoresAndDescribes_WithTimestamp()
    {
        var memory = new TimelineMemory();
        Assert.True(memory.Add("notepad", "输入了 你好", frameId: 12, sourceId: "hwnd:ABC"));
        Assert.True(memory.Add("mspaint", "画了一条线"));
        Assert.False(memory.Add("notepad", "   "));
        Assert.Equal(2, memory.Count);
        Assert.Equal(2, memory.Added);
        var recent = memory.Recent(10);
        Assert.Equal(new[] { "notepad", "mspaint" }, recent.Select(e => e.App).ToArray());
        Assert.Equal(12, recent[0].FrameId);
        Assert.Equal("hwnd:ABC", recent[0].SourceId);
        Assert.Contains("输入了 你好", TimelineMemory.Describe(recent[0]));
        Assert.Contains("mspaint", TimelineMemory.Describe(recent[1]));
    }

    [Fact]
    public void Add_RedactsSecrets_AndLimitsLength()
    {
        var memory = new TimelineMemory();
        memory.Add("browser", "api_key=abcdef123456 已复制");
        var entry = memory.Recent(1)[0];
        Assert.DoesNotContain("abcdef123456", entry.Summary);
        Assert.Contains("api_key=***", entry.Summary);
        memory.Add("notepad", new string('字', 500));
        Assert.True(memory.Recent(1)[0].Summary.Length <= 201);
        memory.Add("notepad", "密码是 hunter2");
        Assert.DoesNotContain("hunter2", memory.Recent(1)[0].Summary);
    }

    [Fact]
    public void Since_ReturnsEntriesInWindow_Ascending()
    {
        var memory = new TimelineMemory();
        var now = DateTimeOffset.UtcNow;
        memory.Add("notepad", "old", at: now.AddMinutes(-30));
        memory.Add("notepad", "mid", at: now.AddMinutes(-2));
        memory.Add("notepad", "new", at: now);
        var recent = memory.Since(now.AddMinutes(-5));
        Assert.Equal(new[] { "mid", "new" }, recent.Select(e => e.Summary).ToArray());
        Assert.Empty(memory.Since(now.AddMinutes(-1), now.AddMinutes(-3)));
    }

    [Fact]
    public void RetainWindow_EvictsOldEntries_AndMaxEntriesCaps()
    {
        var memory = new TimelineMemory(retain: TimeSpan.FromSeconds(1), maxEntries: 3);
        var now = DateTimeOffset.UtcNow;
        memory.Add("a", "1", at: now.AddSeconds(-5));
        memory.Add("a", "2", at: now.AddSeconds(-4));
        memory.Add("a", "3", at: now);
        Assert.Equal(1, memory.Count);
        Assert.Equal(2, memory.Evicted);

        var capped = new TimelineMemory(retain: TimeSpan.FromHours(1), maxEntries: 3);
        for (var i = 0; i < 5; i++) capped.Add("a", "x" + i);
        Assert.Equal(3, capped.Count);
        Assert.Equal(new[] { "x2", "x3", "x4" }, capped.Recent(10).Select(e => e.Summary).ToArray());
    }

    [Fact]
    public void ByApp_NormalizesName_AndFilters()
    {
        var memory = new TimelineMemory();
        memory.Add("C:\\Program Files\\Notepad++\\notepad++.exe", "编辑");
        memory.Add("mspaint", "绘制");
        memory.Add("NOTEPAD++", "再次编辑");
        var filtered = memory.ByApp("notepad++");
        Assert.Equal(2, filtered.Count);
        Assert.Equal(new[] { "编辑", "再次编辑" }, filtered.Select(e => e.Summary).ToArray());
        Assert.Empty(memory.ByApp("unknown"));
    }

    [Fact]
    public void Search_FindsSubstringWithinWindow_CaseInsensitive()
    {
        var memory = new TimelineMemory();
        var now = DateTimeOffset.UtcNow;
        memory.Add("browser", "表格里是 Apple 价格", at: now.AddMinutes(-1));
        memory.Add("browser", "其他内容", at: now.AddMinutes(-1));
        memory.Add("browser", "更早的 apple 记录", at: now.AddMinutes(-30));
        var hits = memory.Search("apple", within: TimeSpan.FromMinutes(5));
        Assert.Single(hits);
        Assert.Contains("Apple 价格", hits[0].Summary);
        Assert.Empty(memory.Search(""));
    }

    [Fact]
    public void Clear_EmptiesEntries_KeepsCounters()
    {
        var memory = new TimelineMemory();
        memory.Add("a", "1");
        memory.Clear();
        Assert.Equal(0, memory.Count);
        Assert.Equal(1, memory.Added);
        Assert.Empty(memory.Recent(5));
    }
}

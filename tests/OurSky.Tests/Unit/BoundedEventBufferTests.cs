using OurSky.Agent;
using Xunit;

namespace OurSky.Tests.Unit;

/// <summary>
/// P1-B3 / E-08：CDP 事件缓冲（有界、截断、Drain、线程安全）。
/// 补齐此前「事件缓冲单测未单独新增」的缺口。
/// </summary>
public class BoundedEventBufferTests
{
    [Fact]
    public void Add_AppendsInOrder_AndDrainReturnsAllThenClears()
    {
        var buffer = new BoundedEventBuffer(maxEntries: 8, maxEntryChars: 1024);
        Assert.False(buffer.Add("event-1"));
        Assert.False(buffer.Add("event-2"));
        Assert.Equal(2, buffer.Count);
        var drained = buffer.Drain();
        Assert.Equal(new[] { "event-1", "event-2" }, drained);
        Assert.Equal(0, buffer.Count);
        Assert.Empty(buffer.Snapshot());
    }

    [Fact]
    public void Add_OverCapacity_DropsOldest_AndReportsDropped()
    {
        var buffer = new BoundedEventBuffer(maxEntries: 3, maxEntryChars: 1024);
        Assert.False(buffer.Add("a"));
        Assert.False(buffer.Add("b"));
        Assert.False(buffer.Add("c"));
        Assert.True(buffer.Add("d")); // 超限，丢最早的
        Assert.Equal(3, buffer.Count);
        Assert.Equal(new[] { "b", "c", "d" }, buffer.Snapshot());
    }

    [Fact]
    public void Add_TruncatesVeryLongEntry()
    {
        var buffer = new BoundedEventBuffer(maxEntries: 4, maxEntryChars: 10);
        buffer.Add(new string('x', 100));
        var entry = Assert.Single(buffer.Snapshot());
        Assert.Equal(10, entry.Length);
    }

    [Fact]
    public void NullAndEmpty_AreAccepted_AsEmptyString()
    {
        var buffer = new BoundedEventBuffer();
        buffer.Add(null!);
        buffer.Add("");
        Assert.Equal(2, buffer.Count);
        Assert.Equal(new[] { "", "" }, buffer.Snapshot());
    }

    [Fact]
    public void Snapshot_IsReadOnly_DoesNotClear()
    {
        var buffer = new BoundedEventBuffer();
        buffer.Add("one");
        var snapshot = buffer.Snapshot();
        Assert.Single(snapshot);
        Assert.Equal(1, buffer.Count);
        Assert.Single(buffer.Drain());
    }

    [Fact]
    public void Clear_Empties_AndCountersReset()
    {
        var buffer = new BoundedEventBuffer();
        buffer.Add("one");
        buffer.Clear();
        Assert.Equal(0, buffer.Count);
        Assert.Empty(buffer.Drain());
    }

    [Fact]
    public void ConcurrentAdd_AndDrain_NeverThrows_AndBounded()
    {
        var buffer = new BoundedEventBuffer(maxEntries: 16, maxEntryChars: 64);
        Parallel.For(0, 2000, i => buffer.Add("evt-" + i));
        Assert.True(buffer.Count <= 16);
        var drained = buffer.Drain();
        Assert.True(drained.Length <= 16);
        Assert.Equal(0, buffer.Count);
    }
}

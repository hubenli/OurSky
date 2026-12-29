using OurSky.Agent;
using Xunit;

namespace OurSky.Tests.Unit;

/// <summary>边听边做：语音起音门控（AgentExecutionGate）的阻塞/放行/超时/取消语义。</summary>
public class AgentExecutionGateTests
{
    [Fact]
    public void NotHeld_WaitAsync_ReturnsImmediately()
    {
        var gate = new AgentExecutionGate();
        Assert.False(gate.IsHeld);
        var task = gate.WaitAsync(default);
        Assert.True(task.IsCompletedSuccessfully);
    }

    [Fact]
    public async Task Hold_BlocksWait_UntilRelease()
    {
        var gate = new AgentExecutionGate();
        gate.Hold(TimeSpan.FromSeconds(30));
        Assert.True(gate.IsHeld);

        var wait = gate.WaitAsync(default);
        await Task.Delay(120);
        Assert.False(wait.IsCompleted, "Hold 期间 WaitAsync 应保持阻塞");

        gate.Release();
        await wait.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.False(gate.IsHeld);
    }

    [Fact]
    public async Task Hold_AutoReleases_WhenDeadlinePasses()
    {
        var gate = new AgentExecutionGate();
        gate.Hold(TimeSpan.FromMilliseconds(120));

        var sw = System.Diagnostics.Stopwatch.StartNew();
        await gate.WaitAsync(default).WaitAsync(TimeSpan.FromSeconds(5));
        sw.Stop();
        Assert.True(sw.Elapsed >= TimeSpan.FromMilliseconds(80), $"门控至少按住到超时：{sw.Elapsed.TotalMilliseconds:0} ms");
        Assert.False(gate.IsHeld);
    }

    [Fact]
    public async Task WaitAsync_RespectsCallerCancellation()
    {
        var gate = new AgentExecutionGate();
        gate.Hold(TimeSpan.FromSeconds(30));
        using var cts = new CancellationTokenSource(TimeSpan.FromMilliseconds(100));

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => gate.WaitAsync(cts.Token));
        Assert.True(gate.IsHeld, "取消不应改变门控自身的按住状态");
    }

    [Fact]
    public void Release_IsIdempotent_AndSafeWithoutHold()
    {
        var gate = new AgentExecutionGate();
        gate.Release();
        gate.Release();
        gate.Hold(TimeSpan.FromMilliseconds(500));
        gate.Release();
        gate.Release();
        Assert.False(gate.IsHeld);
    }

    [Fact]
    public async Task SecondHold_ExtendsDeadline()
    {
        var gate = new AgentExecutionGate();
        gate.Hold(TimeSpan.FromMilliseconds(80));
        await Task.Delay(40);
        gate.Hold(TimeSpan.FromMilliseconds(500));
        await Task.Delay(120);
        Assert.True(gate.IsHeld, "第二次 Hold 应顺延到期时间");
        gate.Release();
    }
}

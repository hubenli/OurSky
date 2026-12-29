using System.Text.Json;
using OurSky.Agent;
using Xunit;

namespace OurSky.Tests.Unit;

public class AgentToolSchedulerTests
{
    private static ToolCall Call(string id, string name) => new(id, name, JsonDocument.Parse("{}").RootElement);

    private sealed class FakeExecutor : IToolExecutor
    {
        public Func<ToolCall, CancellationToken, Task<ToolExecution>> Handler =
            (_, _) => Task.FromResult(new ToolExecution(ToolOutcome.Succeeded, "ok"));
        public readonly List<string> Invoked = new();
        public Task<ToolExecution> ExecuteAsync(ToolCall call, CancellationToken token)
        {
            lock (Invoked) Invoked.Add(call.Name);
            return Handler(call, token);
        }
    }

    private sealed class ConcurrencyProbe
    {
        private int _current;
        public int Max;
        public readonly List<string> StartOrder = new();
        public async Task<ToolExecution> Run(ToolCall call, CancellationToken token, int delayMs = 50)
        {
            var c = Interlocked.Increment(ref _current);
            lock (StartOrder) { StartOrder.Add(call.Name); if (c > Max) Max = c; }
            try { await Task.Delay(delayMs, token); return new ToolExecution(ToolOutcome.Succeeded, "ok"); }
            finally { Interlocked.Decrement(ref _current); }
        }
    }

    private sealed class CollectingSink : IProgressSink
    {
        public readonly List<AgentProgress> Reports = new();
        public void Report(AgentProgress progress) { lock (Reports) Reports.Add(progress); }
    }

    private static ToolRegistry Registry(params (string Name, ToolRisk Risk, FakeExecutor Exec)[] tools)
    {
        var registry = new ToolRegistry();
        foreach (var (name, risk, exec) in tools) registry.Register(new ToolDefinition(name, "desc", risk), exec);
        return registry;
    }

    [Fact]
    public async Task FailedOpenSkipsTypingIntoWrongWindow()
    {
        var open = new FakeExecutor { Handler = (_, _) => Task.FromResult(new ToolExecution(ToolOutcome.Failed, "not found")) };
        var type = new FakeExecutor();
        var scheduler = new ToolScheduler(Registry(("open_app", ToolRisk.StateChanging, open), ("type_text", ToolRisk.StateChanging, type)));
        var results = await scheduler.RunBatchAsync([Call("1", "open_app"), Call("2", "type_text")], default);
        Assert.Equal(ToolOutcome.Cancelled, results[1].Outcome);
        Assert.Empty(type.Invoked);
    }

    [Fact]
    public async Task MouseTakeoverBeforeSecondActionWaitsAndEscPreventsDispatch()
    {
        using var cts = new CancellationTokenSource();
        var write = new FakeExecutor();
        var calls = 0;
        var waiting = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var scheduler = new ToolScheduler(Registry(("write", ToolRisk.StateChanging, write)), waitForUser: async ct =>
        {
            if (++calls < 2) return;
            waiting.SetResult();
            await Task.Delay(Timeout.Infinite, ct);
        });
        var run = scheduler.RunBatchAsync([Call("1", "write"), Call("2", "write")], cts.Token);
        await waiting.Task.WaitAsync(TimeSpan.FromSeconds(2));
        cts.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => run);
        Assert.Single(write.Invoked);
    }

    [Fact]
    public async Task UnknownTool_IsRejected_WithoutExecuting()
    {
        var scheduler = new ToolScheduler(new ToolRegistry());
        var results = await scheduler.RunBatchAsync([Call("1", "missing")], default);
        Assert.Equal(ToolOutcome.Failed, Assert.Single(results).Outcome);
    }

    [Fact]
    public async Task ArgumentsMustBeJsonObject()
    {
        var exec = new FakeExecutor();
        var scheduler = new ToolScheduler(Registry(("read", ToolRisk.ReadOnly, exec)));
        var arrayArgs = new ToolCall("1", "read", JsonDocument.Parse("[]").RootElement);
        var results = await scheduler.RunBatchAsync([arrayArgs], default);
        Assert.Equal(ToolOutcome.Failed, Assert.Single(results).Outcome);
        Assert.Empty(exec.Invoked);
    }

    [Fact]
    public async Task ReadOnlyCalls_RunInParallel()
    {
        var probe = new ConcurrencyProbe();
        var r1 = new FakeExecutor { Handler = (c, t) => probe.Run(c, t) };
        var r2 = new FakeExecutor { Handler = (c, t) => probe.Run(c, t) };
        var scheduler = new ToolScheduler(Registry(("r1", ToolRisk.ReadOnly, r1), ("r2", ToolRisk.ReadOnly, r2)));

        await scheduler.RunBatchAsync([Call("1", "r1"), Call("2", "r2")], default);

        Assert.True(probe.Max >= 2, $"只读工具应并行，实际最大并发 {probe.Max}");
    }

    [Fact]
    public async Task StateChangingCalls_RunSerially_InOrder()
    {
        var probe = new ConcurrencyProbe();
        var w1 = new FakeExecutor { Handler = (c, t) => probe.Run(c, t) };
        var w2 = new FakeExecutor { Handler = (c, t) => probe.Run(c, t) };
        var scheduler = new ToolScheduler(Registry(("w1", ToolRisk.StateChanging, w1), ("w2", ToolRisk.StateChanging, w2)));

        await scheduler.RunBatchAsync([Call("1", "w1"), Call("2", "w2")], default);

        Assert.Equal(1, probe.Max);
        Assert.Equal(new[] { "w1", "w2" }, probe.StartOrder);
    }

    [Fact]
    public async Task WriteWaitsForPrecedingReads_NoOverlap()
    {
        var probe = new ConcurrencyProbe();
        var read = new FakeExecutor { Handler = (c, t) => probe.Run(c, t, 60) };
        var write = new FakeExecutor { Handler = (c, t) => probe.Run(c, t, 30) };
        var scheduler = new ToolScheduler(Registry(("r", ToolRisk.ReadOnly, read), ("w", ToolRisk.StateChanging, write)));

        await scheduler.RunBatchAsync([Call("1", "r"), Call("2", "w")], default);

        Assert.Equal(1, probe.Max); // 写必须等前面的读完成，不能与读重叠
        Assert.Equal(new[] { "r", "w" }, probe.StartOrder);
    }

    [Fact]
    public async Task BumpEpoch_CancelsInFlightRead_AndSkipsRemainingWrites()
    {
        var started = new TaskCompletionSource();
        var release = new TaskCompletionSource();
        var read = new FakeExecutor
        {
            Handler = async (_, token) =>
            {
                started.TrySetResult();
                await release.Task.WaitAsync(token);
                return new ToolExecution(ToolOutcome.Succeeded, "read");
            }
        };
        var write = new FakeExecutor();
        var scheduler = new ToolScheduler(Registry(("r", ToolRisk.ReadOnly, read), ("w", ToolRisk.StateChanging, write)));

        var batch = scheduler.RunBatchAsync([Call("1", "r"), Call("2", "w")], default);
        await started.Task;
        scheduler.BumpEpoch();
        release.TrySetResult();
        var results = await batch;

        Assert.Equal(ToolOutcome.Cancelled, results[0].Outcome);
        Assert.Equal(ToolOutcome.Cancelled, results[1].Outcome);
        Assert.Empty(write.Invoked); // epoch 提升后，剩余写不得派发
    }

    [Fact]
    public async Task IrreversibleDenied_IsNotExecuted()
    {
        var exec = new FakeExecutor();
        var scheduler = new ToolScheduler(Registry(("send", ToolRisk.Irreversible, exec)),
            confirmIrreversible: (_, _) => Task.FromResult(false));

        var results = await scheduler.RunBatchAsync([Call("1", "send")], default);

        Assert.Equal(ToolOutcome.Denied, Assert.Single(results).Outcome);
        Assert.Empty(exec.Invoked);
    }

    [Fact]
    public async Task IrreversibleApproved_IsExecuted()
    {
        var exec = new FakeExecutor();
        var scheduler = new ToolScheduler(Registry(("send", ToolRisk.Irreversible, exec)),
            confirmIrreversible: (_, _) => Task.FromResult(true));

        var results = await scheduler.RunBatchAsync([Call("1", "send")], default);

        Assert.Equal(ToolOutcome.Succeeded, Assert.Single(results).Outcome);
        Assert.Equal(new[] { "send" }, exec.Invoked);
    }

    [Fact]
    public async Task IrreversibleWithoutHandler_FailsClosed()
    {
        var exec = new FakeExecutor();
        var scheduler = new ToolScheduler(Registry(("send", ToolRisk.Irreversible, exec)));

        var results = await scheduler.RunBatchAsync([Call("1", "send")], default);

        Assert.Equal(ToolOutcome.Denied, Assert.Single(results).Outcome);
        Assert.Empty(exec.Invoked);
    }

    [Fact]
    public async Task ResultEnvelope_CarriesIdentityEpochTimestamp()
    {
        var exec = new FakeExecutor();
        var scheduler = new ToolScheduler(Registry(("r", ToolRisk.ReadOnly, exec)));
        var before = DateTimeOffset.UtcNow;

        var result = Assert.Single(await scheduler.RunBatchAsync([Call("42", "r")], default));

        Assert.Equal("42", result.CallId);
        Assert.Equal("r", result.ToolName);
        Assert.Equal(scheduler.Epoch, result.Epoch);
        Assert.True(result.Timestamp >= before);
    }

    [Fact]
    public async Task Progress_IsReportedThroughSink_NotDirectUi()
    {
        var sink = new CollectingSink();
        var exec = new FakeExecutor();
        var scheduler = new ToolScheduler(Registry(("r", ToolRisk.ReadOnly, exec)), progress: sink);

        await scheduler.RunBatchAsync([Call("1", "r")], default);

        Assert.NotEmpty(sink.Reports);
    }

    [Fact]
    public async Task HungExecutorIgnoringCancellation_StillReturnsUnknownAtHardDeadline()
    {
        // 真实日志：click_point 在同步 UIA 查询中挂住，取消令牌无法终止，535.8 秒没有 tool_result。
        var never = new TaskCompletionSource<ToolExecution>(TaskCreationOptions.RunContinuationsAsynchronously);
        var hung = new FakeExecutor { Handler = (_, _) => never.Task };
        var registry = new ToolRegistry();
        registry.Register(new ToolDefinition("hung", "hung", ToolRisk.ReadOnly) { Timeout = TimeSpan.FromMilliseconds(80) }, hung);
        var scheduler = new ToolScheduler(registry);

        var started = System.Diagnostics.Stopwatch.StartNew();
        var result = Assert.Single(await scheduler.RunBatchAsync([Call("1", "hung")], default));
        started.Stop();

        Assert.Equal(ToolOutcome.Unknown, result.Outcome);
        Assert.Equal("tool_timeout", result.Error);
        Assert.True(started.Elapsed < TimeSpan.FromSeconds(2), $"硬超时未生效，实际 {started.Elapsed.TotalSeconds:0.00}s");
        Assert.False(never.Task.IsCompleted);
    }
}

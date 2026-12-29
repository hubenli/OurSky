using OurSky.Agent;
using OurSky.Capture;
using OurSky.Sessions;
using Xunit;

namespace OurSky.Tests.Unit;

/// <summary>对标 Skydive：变化门控帧历史（1A）与执行中改口（1C）。</summary>
public class SkydiveParityTests
{
    private static CaptureFrame Frame(long id, int secondsOffset, string sourceVersion = "v1", int pixel = 4)
    {
        var px = new byte[pixel * pixel * 4];
        return new CaptureFrame(id, DateTimeOffset.UtcNow.AddSeconds(secondsOffset), sourceVersion, new SourceId("display:1"),
            pixel, pixel, CoordinateTransform.Identity, px);
    }

    [Fact]
    public void FrameHistory_KeepsOnlyNewerFrames_AndBoundsByCount()
    {
        var history = new FrameHistory(maxFrames: 3);
        Assert.True(history.Ingest(Frame(1, -30)));
        Assert.True(history.Ingest(Frame(2, -20)));
        Assert.True(history.Ingest(Frame(3, -10)));
        Assert.True(history.Ingest(Frame(4, 0)));
        Assert.Equal(3, history.Count);
        Assert.Equal(new long[] { 2, 3, 4 }, history.Recent(10).Select(f => f.FrameId).ToArray());
        Assert.Equal(1, history.Evicted);
    }

    [Fact]
    public void FrameHistory_DropsStaleOrSameFrame_AndClears()
    {
        var history = new FrameHistory();
        Assert.True(history.Ingest(Frame(10, -1)));
        Assert.False(history.Ingest(Frame(10, 0)));
        Assert.False(history.Ingest(Frame(9, 0)));
        Assert.Equal(1, history.Count);
        Assert.Equal(2, history.DroppedNotNewer);
        Assert.Equal(1, history.Clear());
        Assert.Equal(0, history.Count);
        Assert.Null(history.Latest);
    }

    [Fact]
    public void FrameHistory_BetweenFiltersByTimeWindow_AndDropsExpiredFrames()
    {
        var history = new FrameHistory(maxFrames: 10, maxAge: TimeSpan.FromSeconds(5));
        var old = Frame(1, -120);
        history.Ingest(old);
        var now = DateTimeOffset.UtcNow;
        Assert.True(history.Ingest(Frame(2, -2)));
        Assert.True(history.Ingest(Frame(3, -1)));
        var between = history.Between(now.AddSeconds(-3), now);
        Assert.Equal(new long[] { 2, 3 }, between.Select(f => f.FrameId).ToArray());
        Assert.DoesNotContain(history.Recent(10), f => f.FrameId == old.FrameId);
    }

    [Theory]
    [InlineData("改成红色", true)]
    [InlineData("颜色调成蓝色", true)]
    [InlineData("再加上标题", true)]
    [InlineData("不要用脚本", true)]
    [InlineData("顺便把字号调大一点", true)]
    [InlineData("停止", false)]
    [InlineData("取消任务", false)]
    [InlineData("打开记事本", false)]
    [InlineData("今天天气怎么样", false)]
    [InlineData("帮我搜索最新的新闻", false)]
    public void RevisionPolicy_OnlyTreatsExplicitRevisionsAsCurrentTaskEdits(string text, bool expected)
        => Assert.Equal(expected, AgentRevisionPolicy.IsRevision(text));

    [Fact]
    public void Steering_DrainsPendingUpdatesOnce()
    {
        var steering = new AgentSteering();
        steering.Enqueue("改成红色");
        steering.Enqueue("加上标题");
        Assert.Equal(2, steering.PendingCount);
        Assert.Equal(new[] { "改成红色", "加上标题" }, steering.Drain());
        Assert.Empty(steering.Drain());
    }

    [Fact]
    public void Steering_DrainUpdates_PreservesQuestionKind_AndLegacyDrainStillReturnsTexts()
    {
        var steering = new AgentSteering();
        steering.Enqueue("为什么不动了", AgentSteeringKind.Question);
        steering.Enqueue("改成红色");
        var updates = steering.DrainUpdates();
        Assert.Collection(updates,
            u => { Assert.Equal("为什么不动了", u.Text); Assert.Equal(AgentSteeringKind.Question, u.Kind); },
            u => { Assert.Equal("改成红色", u.Text); Assert.Equal(AgentSteeringKind.Revision, u.Kind); });
        Assert.Empty(steering.DrainUpdates());
        steering.Enqueue("加上标题");
        Assert.Equal(new[] { "加上标题" }, steering.Drain());
    }

    [Fact]
    public async Task AgentLoop_InjectsQuestionSteering_WithQuestionPrompt()
    {
        var registry = new ToolRegistry();
        var echo = new EchoExecutor();
        registry.Register(ToolSchemas.Define("echo", "echo text", ToolRisk.ReadOnly, ("text", "string", "text", true)), echo);
        var steering = new AgentSteering();
        var model = new QuestionSteeringModel(steering);
        var loop = new AgentLoop(model, registry, new ToolScheduler(registry), steering: steering);
        var result = await loop.RunAsync("system", "do something", default);
        Assert.Equal("完成", result.FinalMessage);
        Assert.Contains(model.Histories[1], m => m.Role == AgentRole.User
            && m.Content!.Contains("用户在执行中提问") && m.Content.Contains("为什么不动了"));
        Assert.Contains(model.Histories[1], m => m.Role == AgentRole.User && m.Content!.Contains("不要取消任务"));
        Assert.Equal(1, echo.Invoked);
    }

    [Fact]
    public async Task AgentLoop_AppendsSteeringUpdateBeforeNextModelCall_WithoutReplayingTools()
    {
        var registry = new ToolRegistry();
        var echo = new EchoExecutor();
        registry.Register(ToolSchemas.Define("echo", "echo text", ToolRisk.ReadOnly, ("text", "string", "text", true)), echo);
        var steering = new AgentSteering();
        var model = new SteeringModel(steering);
        var loop = new AgentLoop(model, registry, new ToolScheduler(registry), steering: steering);
        var result = await loop.RunAsync("system", "do something", default);
        Assert.Equal("完成", result.FinalMessage);
        Assert.Contains(model.Histories[1], m => m.Role == AgentRole.User && m.Content!.Contains("改成红色"));
        Assert.Equal(1, echo.Invoked);
    }

    private sealed class EchoExecutor : IToolExecutor
    {
        public int Invoked;
        public Task<ToolExecution> ExecuteAsync(ToolCall call, CancellationToken token)
        {
            Interlocked.Increment(ref Invoked);
            return Task.FromResult(new ToolExecution(ToolOutcome.Succeeded, "ok"));
        }
    }

    private sealed class SteeringModel(AgentSteering steering) : IAgentModelClient
    {
        public readonly List<IReadOnlyList<AgentMessage>> Histories = new();
        public int Calls;
        public string Transport => "fake";
        public Task<AgentTurn> CompleteAsync(IReadOnlyList<AgentMessage> messages, IReadOnlyList<ToolDefinition> tools, CancellationToken token)
        {
            Histories.Add(messages.ToArray());
            if (Calls++ == 0)
            {
                steering.Enqueue("改成红色");
                return Task.FromResult(new AgentTurn(null, [new ToolCall("c1", "echo", System.Text.Json.JsonDocument.Parse("{\"text\":\"x\"}").RootElement)], "fake"));
            }
            return Task.FromResult(new AgentTurn("完成", Array.Empty<ToolCall>(), "fake"));
        }
    }

    private sealed class QuestionSteeringModel(AgentSteering steering) : IAgentModelClient
    {
        public readonly List<IReadOnlyList<AgentMessage>> Histories = new();
        public int Calls;
        public string Transport => "fake";
        public Task<AgentTurn> CompleteAsync(IReadOnlyList<AgentMessage> messages, IReadOnlyList<ToolDefinition> tools, CancellationToken token)
        {
            Histories.Add(messages.ToArray());
            if (Calls++ == 0)
            {
                steering.Enqueue("为什么不动了", AgentSteeringKind.Question);
                return Task.FromResult(new AgentTurn(null, [new ToolCall("c1", "echo", System.Text.Json.JsonDocument.Parse("{\"text\":\"x\"}").RootElement)], "fake"));
            }
            return Task.FromResult(new AgentTurn("完成", Array.Empty<ToolCall>(), "fake"));
        }
    }
}

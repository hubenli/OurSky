using Microsoft.Extensions.Logging.Abstractions;
using OurSky.Diagnostics;
using OurSky.Sessions;
using Xunit;

namespace OurSky.Tests.Unit;

public class TurnPipelineTests
{
    private sealed class CollectingDiagnostics : IDiagnosticSink
    {
        public List<DiagnosticEvent> Events { get; } = new();
        public void Write(DiagnosticEvent diagnosticEvent) => Events.Add(diagnosticEvent);
    }

    private static (SessionCoordinator Sessions, TurnPipeline Pipeline, CollectingDiagnostics Diag) Create()
    {
        var hub = new SessionResourceHub(NullLogger<SessionResourceHub>.Instance);
        var sessions = new SessionCoordinator(NullLogger<SessionCoordinator>.Instance, hub);
        var diag = new CollectingDiagnostics();
        var pipeline = new TurnPipeline(sessions, diag, NullLogger<TurnPipeline>.Instance);
        return (sessions, pipeline, diag);
    }

    [Fact]
    public async Task StaleReply_AfterStop_IsDiscarded_NewTurnAccepted()
    {
        var (sessions, pipeline, diag) = Create();
        await sessions.StartSelectingSourceAsync();
        await sessions.BeginObservingAsync(new ObservationSource(
            new SourceId("s1"), ObservationSourceKind.Display, "d"));

        var accepted = new List<TurnId>();
        var discarded = new List<TurnId>();
        pipeline.ReplyAccepted += (_, r) => accepted.Add(r.TurnId);
        pipeline.ReplyDiscarded += (_, r) => discarded.Add(r.TurnId);

        var turnA = await pipeline.SubmitAsync("问题甲");
        await sessions.StopCurrentTurnAsync();
        var turnB = await pipeline.SubmitAsync("问题乙");

        // 甲迟到返回
        Assert.False(pipeline.TryAcceptReply(new TurnReply(turnA.TurnId, "甲的答案", DateTimeOffset.UtcNow)));
        // 乙正常返回
        Assert.True(pipeline.TryAcceptReply(new TurnReply(turnB.TurnId, "乙的答案", DateTimeOffset.UtcNow)));

        Assert.DoesNotContain(turnA.TurnId, accepted);
        Assert.Contains(turnA.TurnId, discarded);
        Assert.Contains(turnB.TurnId, accepted);
        Assert.Contains(diag.Events, e => e.EventType == "turn.reply.discarded");
    }

    [Fact]
    public async Task DelayedReply_IsAccepted_WhenTurnStillActive()
    {
        var (sessions, pipeline, _) = Create();
        await sessions.StartSelectingSourceAsync();
        await sessions.BeginObservingAsync(new ObservationSource(
            new SourceId("s1"), ObservationSourceKind.Display, "d"));

        TurnReply? got = null;
        pipeline.ReplyAccepted += (_, r) => got = r;

        var turn = await pipeline.SubmitAsync("hello");
        await pipeline.SimulateDelayedReplyAsync(turn.TurnId, "world", TimeSpan.FromMilliseconds(50));

        Assert.NotNull(got);
        Assert.Equal(turn.TurnId, got!.TurnId);
        Assert.Equal("world", got.VisibleText);
    }
}

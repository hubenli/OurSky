using Microsoft.Extensions.Logging.Abstractions;
using OurSky.Automation.Execution;
using OurSky.Capture;
using OurSky.Diagnostics;
using OurSky.Sessions;
using OurSky.Vision;
using OurSky.Vision.Simulated;
using Xunit;

namespace OurSky.Tests.Unit;

public class VisionAskOrchestratorTests
{
    private sealed class CollectingDiagnostics : IDiagnosticSink
    {
        public List<DiagnosticEvent> Events { get; } = new();
        public void Write(DiagnosticEvent diagnosticEvent) => Events.Add(diagnosticEvent);
    }

    private sealed class FakeCapture : IScreenCaptureService
    {
        public bool IsCapturing { get; set; }
        public bool HasValidFrame { get; set; }
        public ObservationSource? ActiveSource { get; set; }
        public CaptureStats Stats { get; set; } = new(0, 0, 0, 0, 0);
        public CaptureFailureReason LastFailure { get; set; }
        #pragma warning disable CS0067
        public event EventHandler<CaptureFrame>? FrameArrived;
        public event EventHandler<CaptureFailureReason>? CaptureFailed;
#pragma warning restore CS0067
        public CaptureFrame? Latest;

        public Task StartAsync(ObservationSource source, CancellationToken cancellationToken = default)
        {
            ActiveSource = source;
            IsCapturing = true;
            return Task.CompletedTask;
        }

        public Task StopAsync(CancellationToken cancellationToken = default)
        {
            IsCapturing = false;
            return Task.CompletedTask;
        }

        public CaptureFrame? TryGetLatestFrame() => HasValidFrame ? Latest : null;
        public void InvalidateLatest(CaptureFailureReason reason) { HasValidFrame = false; LastFailure = reason; }
        public Task<CaptureFrame?> CaptureOneAsync(ObservationSource source, TimeSpan timeout, CancellationToken cancellationToken = default)
            => Task.FromResult(TryGetLatestFrame());
        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }

    private static async Task<(VisionAskOrchestrator Orch, SessionCoordinator Sessions, FakeCapture Cap, ActionExecutionCounter Counter, CollectingDiagnostics Diag)> CreateAsync()
    {
        var hub = new SessionResourceHub(NullLogger<SessionResourceHub>.Instance);
        var sessions = new SessionCoordinator(NullLogger<SessionCoordinator>.Instance, hub);
        var diag = new CollectingDiagnostics();
        var turns = new TurnPipeline(sessions, diag, NullLogger<TurnPipeline>.Instance);
        var cap = new FakeCapture
        {
            HasValidFrame = true,
            Latest = new CaptureFrame(
                7,
                DateTimeOffset.UtcNow,
                "v1",
                new SourceId("display:1"),
                800,
                600,
                CoordinateTransform.Identity,
                ReadOnlyMemory<byte>.Empty)
        };
        var gate = new ImageRequestGate();
        var counter = new ActionExecutionCounter();
        var orch = new VisionAskOrchestrator(
            new SimulatedVisionClient(),
            sessions,
            turns,
            cap,
            gate,
            counter,
            diag,
            NullLogger<VisionAskOrchestrator>.Instance);

        await sessions.StartSelectingSourceAsync();
        await sessions.BeginObservingAsync(new ObservationSource(new SourceId("display:1"), ObservationSourceKind.Display, "d"));
        return (orch, sessions, cap, counter, diag);
    }

    [Fact]
    public async Task TextOnlySession_AnswersWithoutObservationOrImage()
    {
        var (orch, sessions, cap, _, _) = await CreateAsync();
        await sessions.EndAsync();
        await sessions.StartTextSessionAsync();
        var outcome = await orch.AskAsync("请润色这句话");
        Assert.Null(sessions.CurrentSource);
        Assert.False(cap.IsCapturing);
        Assert.False(outcome.ImageAttached);
        Assert.False(outcome.RejectedAsInvalid);
    }

    [Fact]
    public async Task TextOnlySession_CannotUseCachedFrameForScreenQuestion()
    {
        var (orch, sessions, _, _, _) = await CreateAsync();
        await sessions.EndAsync();
        await sessions.StartTextSessionAsync();
        await Assert.ThrowsAsync<InvalidOperationException>(() => orch.AskAsync("看一下我的屏幕"));
    }

    [Fact]
    public async Task Locate_WithFrame_DrawsAnnotations_NoExecution()
    {
        var (orch, _, _, counter, _) = await CreateAsync();
        VisionTurnOutcome? got = null;
        orch.OutcomeAccepted += (_, o) => got = o;

        var outcome = await orch.AskAsync("请标出方案和运行");
        Assert.False(outcome.RejectedAsInvalid);
        Assert.NotNull(outcome.Annotations);
        Assert.True(outcome.Annotations!.Count >= 2);
        Assert.Null(outcome.Plan);
        Assert.True(outcome.ImageAttached);
        Assert.Equal(0, counter.Count);
        Assert.NotNull(got);
    }

    [Fact]
    public async Task ExplainOnly_StripsPlan_NoExecution()
    {
        var (orch, _, _, counter, diag) = await CreateAsync();
        // 「只指出发送在哪」——讲解，不得出计划
        var outcome = await orch.AskAsync("只指出发送在哪，别点击");
        Assert.False(outcome.RejectedAsInvalid);
        Assert.Null(outcome.Plan);
        Assert.True(outcome.Intent.ExplanationOnly);
        Assert.Equal(0, counter.Count);
    }

    [Fact]
    public async Task PlanPreview_DoesNotExecute()
    {
        var (orch, _, _, counter, _) = await CreateAsync();
        var outcome = await orch.AskAsync("请给出填好并发送的步骤");
        Assert.False(outcome.RejectedAsInvalid);
        Assert.NotNull(outcome.Plan);
        Assert.Equal(3, outcome.Plan!.Steps.Count);
        Assert.Equal(0, counter.Count);
        Assert.Equal(0, outcome.ExecutionCount);
    }

    [Fact]
    public async Task P3_AfterPriorApprovedP5Execution_DoesNotRequireGlobalCounterAtZero()
    {
        var (orch, _, _, counter, _) = await CreateAsync();
        // 模拟此前已有一次经批准、经核验的 P5 派发，全局计数不再为零。
        counter.Increment();
        counter.Increment();
        Assert.Equal(2, counter.Count);

        var outcome = await orch.AskAsync("请给出填好并发送的步骤");

        Assert.False(outcome.RejectedAsInvalid);
        Assert.NotNull(outcome.Plan);
        Assert.Equal(0, outcome.ExecutionCount); // 本次 P3 提问自身新增派发为 0
        Assert.Equal(2, counter.Count); // 不改写 P5 已累计的计数
    }

    [Fact]
    public async Task Rewrite_DoesNotAttachImage()
    {
        var (orch, _, _, _, _) = await CreateAsync();
        var outcome = await orch.AskAsync("请改写上一句");
        Assert.False(outcome.ImageAttached);
        Assert.False(outcome.RejectedAsInvalid);
        Assert.Null(outcome.Annotations);
        Assert.Null(outcome.Plan);
    }

    [Fact]
    public async Task InjectedBlank_IsRejected()
    {
        var (orch, _, _, counter, diag) = await CreateAsync();
        var outcome = await orch.AskAsync("注入空白JSON");
        Assert.True(outcome.RejectedAsInvalid);
        Assert.Equal("empty_json_or_blank_response", outcome.RejectionReason);
        Assert.Null(outcome.Plan);
        Assert.Equal(0, counter.Count);
        Assert.Contains(diag.Events, e => e.EventType == "vision.response.rejected");
    }

    [Fact]
    public async Task InjectedUnknownAction_IsRejected()
    {
        var (orch, _, _, counter, _) = await CreateAsync();
        var outcome = await orch.AskAsync("注入未知动作");
        Assert.True(outcome.RejectedAsInvalid);
        Assert.Equal("plan_unknown_action", outcome.RejectionReason);
        Assert.Equal(0, counter.Count);
    }
}

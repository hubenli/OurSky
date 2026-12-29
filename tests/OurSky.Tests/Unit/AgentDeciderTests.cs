using System.Net;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using OurSky.Agent;
using Xunit;

namespace OurSky.Tests.Unit;

/// <summary>S1-B：快慢双决策（离线启发式、模型兜底、失败回退、完成/风险闸门）。</summary>
[Collection("EnvironmentVariables")]
public class AgentDeciderTests
{
    private const string OkBody = """{"choices":[{"message":{"role":"assistant","content":"{\"answer\":true,\"reason\":\"有发送语义\"}"}}]}""";

    private sealed class TinyHandler(string body, HttpStatusCode status = HttpStatusCode.OK) : HttpMessageHandler
    {
        public readonly List<string> Bodies = new();
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var requestBody = await request.Content!.ReadAsStringAsync(cancellationToken);
            lock (Bodies) Bodies.Add(requestBody);
            return new HttpResponseMessage(status) { Content = new StringContent(body, Encoding.UTF8, "application/json") };
        }
    }

    private static AgentModelOptions Options => new() { BaseUrl = "http://127.0.0.1:1/v1", ApiKey = "k", Model = "m" };

    [Fact]
    public void Heuristic_IsDone_ReflectsMissingEvidence()
    {
        var done = HeuristicAgentDecider.Decide(new AgentDecisionQuestion(AgentDecisionKind.IsDone, "goal"));
        Assert.True(done!.Answer);
        var pending = HeuristicAgentDecider.Decide(new AgentDecisionQuestion(AgentDecisionKind.IsDone, "goal",
            MissingEvidence: "操作已派发，尚未通过 see_screen 核验结果。"));
        Assert.False(pending!.Answer);
        Assert.Contains("尚未", pending.Reason);
        Assert.Null(HeuristicAgentDecider.Decide(new AgentDecisionQuestion((AgentDecisionKind)99, "goal")));
    }

    [Fact]
    public void Heuristic_ShouldObserve_OnlyWhenMissingEvidenceIsAboutObservation()
    {
        Assert.True(HeuristicAgentDecider.Decide(new AgentDecisionQuestion(AgentDecisionKind.ShouldObserve, "g",
            MissingEvidence: "操作已派发，尚未通过 see_screen 核验结果。", ObservationHint: "see_screen"))!.Answer);
        Assert.False(HeuristicAgentDecider.Decide(new AgentDecisionQuestion(AgentDecisionKind.ShouldObserve, "g",
            MissingEvidence: "尚无成功操作记录。"))!.Answer);
        Assert.False(HeuristicAgentDecider.Decide(new AgentDecisionQuestion(AgentDecisionKind.ShouldObserve, "g"))!.Answer);
    }

    [Fact]
    public void Heuristic_Risk_EscalatesSensitiveControlsAndDangerousChords_AndAbstainsWhenUndecidable()
    {
        var sensitive = HeuristicAgentDecider.Decide(new AgentDecisionQuestion(AgentDecisionKind.IsRisky, "g",
            ToolName: "click_control", ToolArguments: JsonDocument.Parse("{\"name\":\"发送\"}").RootElement));
        Assert.True(sensitive!.Answer);
        var danger = HeuristicAgentDecider.Decide(new AgentDecisionQuestion(AgentDecisionKind.IsRisky, "g",
            ToolName: "press_hotkey", ToolArguments: JsonDocument.Parse("{\"chord\":\"Ctrl+Enter\"}").RootElement));
        Assert.True(danger!.Answer);
        var plain = HeuristicAgentDecider.Decide(new AgentDecisionQuestion(AgentDecisionKind.IsRisky, "g",
            ToolName: "scroll", ToolArguments: JsonDocument.Parse("{\"x\":1,\"y\":2,\"units\":-3}").RootElement));
        Assert.False(plain!.Answer);
        // 普通控件是否敏感需要上下文，启发式应弃权，交给模型或原风险级别。
        Assert.Null(HeuristicAgentDecider.Decide(new AgentDecisionQuestion(AgentDecisionKind.IsRisky, "g",
            ToolName: "click_control", ToolArguments: JsonDocument.Parse("{\"name\":\"帮助\"}").RootElement)));
    }

    [Fact]
    public async Task ModelDecider_IsNotCalled_WhenHeuristicAnswers()
    {
        var handler = new TinyHandler(OkBody);
        var decider = new OpenAiAgentDecider(new HttpClient(handler), Options, new HeuristicAgentDecider());
        var decision = await decider.DecideAsync(new AgentDecisionQuestion(AgentDecisionKind.IsDone, "g"), default);
        Assert.True(decision!.Answer);
        Assert.False(decision.UsedModel);
        Assert.Equal(0, decider.ModelCalls);
        Assert.Empty(handler.Bodies);
    }

    [Fact]
    public async Task ModelDecider_HandlesAbstainedQuestion_AndParsesAnswer()
    {
        var handler = new TinyHandler(OkBody);
        var decider = new OpenAiAgentDecider(new HttpClient(handler), Options, new HeuristicAgentDecider());
        var decision = await decider.DecideAsync(new AgentDecisionQuestion(AgentDecisionKind.IsRisky, "g",
            ToolName: "click_control", ToolArguments: JsonDocument.Parse("{\"name\":\"帮助\"}").RootElement), default);
        Assert.True(decision!.Answer);
        Assert.True(decision.UsedModel);
        Assert.Equal(1, decider.ModelCalls);
        Assert.Single(handler.Bodies);
        Assert.Contains("\"response_format\":{\"type\":\"json_object\"}", handler.Bodies[0]);
        Assert.Contains("click_control", handler.Bodies[0]);
    }

    [Fact]
    public async Task ModelDecider_FallsBackToNull_OnHttpErrorOrBadJson()
    {
        var bad = new OpenAiAgentDecider(new HttpClient(new TinyHandler("not json at all")), Options);
        var q = new AgentDecisionQuestion(AgentDecisionKind.IsRisky, "g", ToolName: "click_control", ToolArguments: JsonDocument.Parse("{\"name\":\"帮助\"}").RootElement);
        Assert.Null(await bad.DecideAsync(q, default));
        Assert.Equal(1, bad.Failures);

        var error = new OpenAiAgentDecider(new HttpClient(new TinyHandler("", HttpStatusCode.InternalServerError)), Options);
        Assert.Null(await error.DecideAsync(q, default));
        Assert.Equal(1, error.Failures);
    }

    [Fact]
    public void ParseDecision_AcceptsBoolOrStringAndRejectsGarbage()
    {
        Assert.True(OpenAiAgentDecider.ParseDecision(OkBody, out var d) && d!.Answer && d.UsedModel);
        Assert.True(OpenAiAgentDecider.ParseDecision(
            """{"choices":[{"message":{"content":"{\"answer\":\"false\",\"reason\":\"不确定\"}"}}]}""", out var d2) && !d2!.Answer);
        Assert.False(OpenAiAgentDecider.ParseDecision("""{"choices":[{"message":{"content":"{}"}}]}""", out _));
        Assert.False(OpenAiAgentDecider.ParseDecision("nope", out _));
    }

    [Fact]
    public async Task Scheduler_RiskReviewEscalatesToConfirmation_AndRespectsDenial()
    {
        var registry = new ToolRegistry();
        var exec = new RecordingExecutor();
        registry.Register(new ToolDefinition("click_control", "click", ToolRisk.StateChanging), exec);
        var reviewed = 0;
        var confirmed = 0;
        var scheduler = new ToolScheduler(registry,
            confirmIrreversible: (_, _) => { Interlocked.Increment(ref confirmed); return Task.FromResult(false); },
            riskReview: (_, _) => { Interlocked.Increment(ref reviewed); return Task.FromResult<bool?>(true); });
        var call = new ToolCall("c1", "click_control", JsonDocument.Parse("{\"name\":\"发送\"}").RootElement);
        var result = Assert.Single(await scheduler.RunBatchAsync([call], default));
        Assert.Equal(ToolOutcome.Denied, result.Outcome);
        Assert.Equal("decider_escalated", result.Error);
        Assert.Equal(1, reviewed);
        Assert.Equal(1, confirmed);
        Assert.Equal(0, exec.Invoked);
    }

    [Fact]
    public async Task Scheduler_RiskReviewNotEscalated_LeavesNormalFlowUntouched()
    {
        var registry = new ToolRegistry();
        var exec = new RecordingExecutor();
        registry.Register(new ToolDefinition("scroll", "scroll", ToolRisk.StateChanging), exec);
        var confirmed = 0;
        var scheduler = new ToolScheduler(registry,
            confirmIrreversible: (_, _) => { Interlocked.Increment(ref confirmed); return Task.FromResult(false); },
            riskReview: (_, _) => Task.FromResult<bool?>(false));
        var call = new ToolCall("c1", "scroll", JsonDocument.Parse("{}").RootElement);
        var result = Assert.Single(await scheduler.RunBatchAsync([call], default));
        Assert.Equal(ToolOutcome.Succeeded, result.Outcome);
        Assert.Equal(0, confirmed);
        Assert.Equal(1, exec.Invoked);
    }

    [Fact]
    public async Task Scheduler_WithoutRiskReview_NeverCallsConfirmForStateChanging()
    {
        var registry = new ToolRegistry();
        var exec = new RecordingExecutor();
        registry.Register(new ToolDefinition("scroll", "scroll", ToolRisk.StateChanging), exec);
        var scheduler = new ToolScheduler(registry);
        var result = Assert.Single(await scheduler.RunBatchAsync([new ToolCall("c1", "scroll", JsonDocument.Parse("{}").RootElement)], default));
        Assert.Equal(ToolOutcome.Succeeded, result.Outcome);
        Assert.Equal(1, exec.Invoked);
    }

    [Fact]
    public async Task AgentLoop_WithoutDecider_BehavesAsBefore()
    {
        var registry = new ToolRegistry();
        var model = new ScriptedModel(new AgentTurn("完成", [], "fake"));
        var loop = new AgentLoop(model, registry, new ToolScheduler(registry));
        var result = await loop.RunAsync("sys", "goal", default);
        Assert.Equal("完成", result.FinalMessage);
    }

    [Fact]
    public async Task AgentLoop_WithDecider_ReportsIncompleteCompletion_ButStillReturnsModelText()
    {
        var registry = new ToolRegistry();
        var model = new ScriptedModel(new AgentTurn("已完成", [], "fake"));
        var decider = new StubDecider(new AgentDecision(false, "缺少动作记录"));
        var progress = new List<AgentProgress>();
        var loop = new AgentLoop(model, registry, new ToolScheduler(registry), decider: decider);
        var result = await loop.RunAsync("sys", "今天天气怎么样", default, progress.Add);
        Assert.Equal("已完成", result.FinalMessage);
        Assert.Equal(1, decider.Calls);
        Assert.Contains(progress, p => p.Message.Contains("快决策"));
    }

    [Fact]
    public async Task AgentLoop_DeciderFailure_IsSwallowedAndLoopContinues()
    {
        var registry = new ToolRegistry();
        var model = new ScriptedModel(new AgentTurn("完成", [], "fake"));
        var loop = new AgentLoop(model, registry, new ToolScheduler(registry), decider: new ThrowingDecider());
        var result = await loop.RunAsync("sys", "goal", default);
        Assert.Equal("完成", result.FinalMessage);
    }

    [Fact]
    public void Factory_DefaultsToOff_AndParsesKnownModes()
    {
        var previous = Environment.GetEnvironmentVariable(AgentDeciderFactory.ModeEnv);
        try
        {
            Environment.SetEnvironmentVariable(AgentDeciderFactory.ModeEnv, null);
            Assert.Null(AgentDeciderFactory.FromEnvironment(new HttpClient(), Options));
            Environment.SetEnvironmentVariable(AgentDeciderFactory.ModeEnv, "off");
            Assert.Null(AgentDeciderFactory.FromEnvironment(new HttpClient(), Options));
            Environment.SetEnvironmentVariable(AgentDeciderFactory.ModeEnv, "heuristic");
            Assert.IsType<HeuristicAgentDecider>(AgentDeciderFactory.FromEnvironment(new HttpClient(), Options));
            Environment.SetEnvironmentVariable(AgentDeciderFactory.ModeEnv, "deepseek:deepseek-flash");
            Assert.IsType<OpenAiAgentDecider>(AgentDeciderFactory.FromEnvironment(new HttpClient(), Options));
            Environment.SetEnvironmentVariable(AgentDeciderFactory.ModeEnv, "bogus-mode");
            Assert.Null(AgentDeciderFactory.FromEnvironment(new HttpClient(), Options));
        }
        finally { Environment.SetEnvironmentVariable(AgentDeciderFactory.ModeEnv, previous); }
    }

    private sealed class RecordingExecutor : IToolExecutor
    {
        public int Invoked;
        public Task<ToolExecution> ExecuteAsync(ToolCall call, CancellationToken token)
        {
            Interlocked.Increment(ref Invoked);
            return Task.FromResult(new ToolExecution(ToolOutcome.Succeeded, "ok"));
        }
    }

    private sealed class ScriptedModel(AgentTurn turn) : IAgentModelClient
    {
        public string Transport => "fake";
        public Task<AgentTurn> CompleteAsync(IReadOnlyList<AgentMessage> messages, IReadOnlyList<ToolDefinition> tools, CancellationToken token)
            => Task.FromResult(turn);
    }

    private sealed class StubDecider(AgentDecision decision) : IAgentDecider
    {
        public int Calls;
        public Task<AgentDecision?> DecideAsync(AgentDecisionQuestion question, CancellationToken token)
        {
            Interlocked.Increment(ref Calls);
            return Task.FromResult<AgentDecision?>(decision);
        }
    }

    private sealed class ThrowingDecider : IAgentDecider
    {
        public Task<AgentDecision?> DecideAsync(AgentDecisionQuestion question, CancellationToken token)
            => throw new InvalidOperationException("boom");
    }
}


using System.Net;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using OurSky.Agent;
using Xunit;

namespace OurSky.Tests.Unit;

public class AgentLoopTests
{
    private sealed class ScriptedModel(params AgentTurn[] turns) : IAgentModelClient
    {
        public readonly List<IReadOnlyList<AgentMessage>> Histories = new();
        public int Calls;
        public string Transport => "fake";
        public Task<AgentTurn> CompleteAsync(IReadOnlyList<AgentMessage> messages, IReadOnlyList<ToolDefinition> tools, CancellationToken token)
        {
            Histories.Add(messages.ToArray());
            return Task.FromResult(turns[Calls++]);
        }
    }

    private sealed class EchoExecutor : IToolExecutor
    {
        public Task<ToolExecution> ExecuteAsync(ToolCall call, CancellationToken token)
            => Task.FromResult(new ToolExecution(ToolOutcome.Succeeded, "echo:" + call.Arguments.GetProperty("text").GetString(),
                JsonSerializer.SerializeToElement(new { echoed = call.Arguments.GetProperty("text").GetString() })));
    }

    private static ToolCall Call(string name, object args, string id = "c1")
        => new(id, name, JsonDocument.Parse(JsonSerializer.Serialize(args)).RootElement);

    private static AgentTurn ToolTurn(string name, object args, string id = "c1")
        => new(null, [Call(name, args, id)], "fake");

    [Fact]
    public async Task Loop_ExecutesModelChosenTool_FeedsStructuredResultBack_ThenReturnsFinal()
    {
        var registry = new ToolRegistry();
        registry.Register(ToolSchemas.Define("echo", "echo text", ToolRisk.ReadOnly, ("text", "string", "text", true)), new EchoExecutor());
        var scheduler = new ToolScheduler(registry);
        var model = new ScriptedModel(ToolTurn("echo", new { text = "hi" }), new AgentTurn("最终完成", Array.Empty<ToolCall>(), "fake", 20, 5));
        var loop = new AgentLoop(model, registry, scheduler);

        var result = await loop.RunAsync("system prompt", "do echo then finish", default);

        Assert.Equal("最终完成", result.FinalMessage);
        Assert.Equal(2, result.Turns);
        Assert.Equal(2, result.ModelCalls);
        Assert.Equal(1, result.ToolCalls);
        Assert.Equal(25, result.PromptTokens + result.CompletionTokens);
        Assert.Equal(2, model.Histories.Count);
        var second = model.Histories[1];
        Assert.Equal(new[] { AgentRole.System, AgentRole.User, AgentRole.Assistant, AgentRole.Tool }, second.Select(m => m.Role).ToArray());
        Assert.Equal("c1", second[3].ToolCallId);
        Assert.Equal("echo", second[3].ToolName);
        Assert.Contains("\"echoed\":\"hi\"", second[3].Content);
        Assert.Contains("\"outcome\":\"Succeeded\"", second[3].Content);
        Assert.Contains("最终完成", result.Transcript[^1].Content);
    }

    [Fact]
    public async Task Loop_ReturnsFailedToolResultToModel_ForRecoveryInsteadOfCrashing()
    {
        var registry = new ToolRegistry();
        var model = new ScriptedModel(ToolTurn("not_registered", new { }), new AgentTurn("工具不存在，我改走别的办法。", Array.Empty<ToolCall>(), "fake"));
        var loop = new AgentLoop(model, registry, new ToolScheduler(registry));

        var result = await loop.RunAsync("system", "do something", default);

        Assert.Equal("工具不存在，我改走别的办法。", result.FinalMessage);
        var toolMsg = model.Histories[1].Single(m => m.Role == AgentRole.Tool);
        Assert.Contains("\"outcome\":\"Failed\"", toolMsg.Content);
        using var resultDoc = JsonDocument.Parse(toolMsg.Content!);
        Assert.Contains("未注册", resultDoc.RootElement.GetProperty("summary").GetString());
    }

    [Fact]
    public async Task ClickAloneIsNotEvidenceOfCompletionAndIsNeverAutomaticallyReplayed()
    {
        var registry = new ToolRegistry();
        registry.Register(ToolSchemas.Define("click_control", "click", ToolRisk.StateChanging), new EchoExecutor());
        registry.Register(ToolSchemas.Define("get_ui_snapshot", "observe", ToolRisk.ReadOnly), new EchoExecutor());
        var model = new ScriptedModel(ToolTurn("click_control", new { text = "三角形" }), new("好了", [], "fake"),
            ToolTurn("get_ui_snapshot", new { text = "三角形已选中" }, "s"), new("已选中三角形", [], "fake"));
        var result = await new AgentLoop(model, registry, new ToolScheduler(registry)).RunAsync("sys", "点击三角形", default,
            history: [new(AgentRole.User, "在画图里"), new(AgentRole.Assistant, "选哪个形状？")]);
        Assert.Equal("在画图里", model.Histories[0][1].Content);
        Assert.Contains("核验", model.Histories[2].Last().Content);
        Assert.Single(result.Transcript, m => m.ToolName == "click_control");
        Assert.Equal("已选中三角形", result.FinalMessage);
    }

    [Fact]
    public async Task Loop_HasNoSixteenTurnHardCap()
    {
        var registry = new ToolRegistry();
        registry.Register(ToolSchemas.Define("echo", "echo text", ToolRisk.ReadOnly, ("text", "string", "text", true)), new EchoExecutor());
        var turns = Enumerable.Range(1, 18).Select(i => ToolTurn("echo", new { text = i.ToString() }, "c" + i))
            .Append(new AgentTurn("十八轮后完成", Array.Empty<ToolCall>(), "fake")).ToArray();
        var model = new ScriptedModel(turns);
        var loop = new AgentLoop(model, registry, new ToolScheduler(registry));

        var result = await loop.RunAsync("system", "long tool task", default);

        Assert.Equal("十八轮后完成", result.FinalMessage);
        Assert.Equal(19, result.Turns);
        Assert.Equal(18, result.ToolCalls);
        Assert.Equal(19, model.Calls);
    }

    private sealed class FlakyModel(Exception firstError, AgentTurn then) : IAgentModelClient
    {
        public int Calls;
        public string Transport => "fake";
        public Task<AgentTurn> CompleteAsync(IReadOnlyList<AgentMessage> messages, IReadOnlyList<ToolDefinition> tools, CancellationToken token)
        {
            if (Calls++ == 0) throw firstError;
            return Task.FromResult(then);
        }
    }

    [Fact]
    public async Task ModelProtocolErrorOnce_IsRetriedWithCorrectiveMessage_ThenCompletes()
    {
        var registry = new ToolRegistry();
        var flaky = new FlakyModel(new AgentProtocolException("严格工具信封不是合法 JSON 对象。"), new AgentTurn("恢复后的最终答复", Array.Empty<ToolCall>(), "fake"));
        var reports = new List<AgentProgress>();
        var loop = new AgentLoop(flaky, registry, new ToolScheduler(registry));

        var result = await loop.RunAsync("system", "goal", default, reports.Add);

        Assert.Equal("恢复后的最终答复", result.FinalMessage);
        Assert.Equal(2, result.ModelCalls);
        Assert.Equal(2, flaky.Calls);
        Assert.Contains(reports, r => r.Message.Contains("协议", StringComparison.Ordinal));
    }

    [Fact]
    public async Task ModelTransientHttp502_IsRetried_ThenCompletes()
    {
        var registry = new ToolRegistry();
        var flaky = new FlakyModel(new AgentHttpException(502, "bad gateway"), new AgentTurn("服务恢复后完成", Array.Empty<ToolCall>(), "fake"));
        var loop = new AgentLoop(flaky, registry, new ToolScheduler(registry));

        var result = await loop.RunAsync("system", "goal", default);

        Assert.Equal("服务恢复后完成", result.FinalMessage);
        Assert.Equal(2, result.ModelCalls);
        Assert.Equal(2, flaky.Calls);
    }

    [Fact]
    public async Task Loop_ReportsProgressThroughCallback_NotUiThread()
    {
        var registry = new ToolRegistry();
        registry.Register(ToolSchemas.Define("echo", "echo text", ToolRisk.ReadOnly, ("text", "string", "text", true)), new EchoExecutor());
        var model = new ScriptedModel(ToolTurn("echo", new { text = "x" }), new AgentTurn("done", Array.Empty<ToolCall>(), "fake"));
        var reports = new List<AgentProgress>();
        var loop = new AgentLoop(model, registry, new ToolScheduler(registry));

        await loop.RunAsync("system", "goal", default, reports.Add);

        Assert.Contains(reports, r => r.Message.Contains("echo", StringComparison.OrdinalIgnoreCase));
        Assert.Contains(reports, r => r.Message.Contains("最终答复"));
    }

    private sealed class ClickFailsExecutor : IToolExecutor
    {
        public Task<ToolExecution> ExecuteAsync(ToolCall call, CancellationToken token)
            => Task.FromResult(new ToolExecution(ToolOutcome.Failed, "坐标不在目标窗口内", Error: "gui_error: 坐标不在目标窗口内"));
    }

    private sealed class ScreenOkExecutor : IToolExecutor
    {
        public Task<ToolExecution> ExecuteAsync(ToolCall call, CancellationToken token)
            => Task.FromResult(new ToolExecution(ToolOutcome.Succeeded, "画面"));
    }

    private sealed class FlakyClickExecutor : IToolExecutor
    {
        private int _calls;
        public Task<ToolExecution> ExecuteAsync(ToolCall call, CancellationToken token)
            => Task.FromResult(++_calls <= 2
                ? new ToolExecution(ToolOutcome.Failed, "坐标不在目标窗口内", Error: "gui_error: x")
                : new ToolExecution(ToolOutcome.Succeeded, "已点击"));
    }

    [Fact]
    public async Task InterleavedReadSuccess_DoesNotResetRepeatedToolFailureLimit()
    {
        // 2026-12-28 日志复盘：click_point 失败后夹一次 see_screen 成功，旧计数器被清零 → 无限重试。
        var registry = new ToolRegistry();
        registry.Register(ToolSchemas.Define("click_point", "click", ToolRisk.StateChanging), new ClickFailsExecutor());
        registry.Register(ToolSchemas.Define("see_screen", "see", ToolRisk.ReadOnly), new ScreenOkExecutor());
        var model = new ScriptedModel(
            ToolTurn("click_point", new { x = 10, y = 10 }, "c1"),
            ToolTurn("see_screen", new { }, "c2"),
            ToolTurn("click_point", new { x = 11, y = 10 }, "c3"),
            ToolTurn("see_screen", new { }, "c4"),
            ToolTurn("click_point", new { x = 12, y = 10 }, "c5"));
        var loop = new AgentLoop(model, registry, new ToolScheduler(registry));

        var error = await Assert.ThrowsAsync<InvalidOperationException>(() => loop.RunAsync("system", "click", default));

        Assert.Contains("click_point", error.Message);
        Assert.Contains("连续失败 3 次", error.Message);
        Assert.Equal(5, model.Calls);
    }

    [Fact]
    public async Task SameToolSuccess_ResetsItsFailureCount()
    {
        var registry = new ToolRegistry();
        registry.Register(ToolSchemas.Define("click_point", "click", ToolRisk.StateChanging), new FlakyClickExecutor());
        registry.Register(ToolSchemas.Define("see_screen", "see", ToolRisk.ReadOnly), new ScreenOkExecutor());
        var model = new ScriptedModel(
            ToolTurn("click_point", new { x = 10, y = 10 }, "c1"),
            ToolTurn("see_screen", new { }, "c2"),
            ToolTurn("click_point", new { x = 11, y = 10 }, "c3"),
            ToolTurn("see_screen", new { }, "c4"),
            ToolTurn("click_point", new { x = 12, y = 10 }, "c5"),
            ToolTurn("see_screen", new { }, "c6"),
            new AgentTurn("完成", Array.Empty<ToolCall>(), "fake"));
        var loop = new AgentLoop(model, registry, new ToolScheduler(registry));

        var result = await loop.RunAsync("system", "click", default);

        Assert.Equal("完成", result.FinalMessage);
        Assert.Equal(7, result.Turns);
    }

    private sealed class NoopExecutor : IToolExecutor
    {
        public Task<ToolExecution> ExecuteAsync(ToolCall call, CancellationToken token)
            => Task.FromResult(new ToolExecution(ToolOutcome.Succeeded, "ok"));
    }

    [Fact]
    public async Task RepeatedIdenticalSuccessfulAction_GetsSpecificNoProgressReminderWithoutHardStop()
    {
        var registry = new ToolRegistry();
        registry.Register(ToolSchemas.Define("click_point", "click", ToolRisk.StateChanging,
            ("x", "integer", "x", true), ("y", "integer", "y", true)), new NoopExecutor());
        registry.Register(ToolSchemas.Define("see_screen", "observe", ToolRisk.ReadOnly), new NoopExecutor());
        var model = new ScriptedModel(
            ToolTurn("click_point", new { x = 10, y = 10 }, "c1"),
            ToolTurn("see_screen", new { }, "c2"),
            ToolTurn("click_point", new { x = 10, y = 10 }, "c3"),
            ToolTurn("see_screen", new { }, "c4"),
            ToolTurn("click_point", new { x = 10, y = 10 }, "c5"),
            ToolTurn("see_screen", new { }, "c6"),
            new AgentTurn("完成", Array.Empty<ToolCall>(), "fake"));
        var loop = new AgentLoop(model, registry, new ToolScheduler(registry));

        var result = await loop.RunAsync("system", "click", default);

        Assert.Equal("完成", result.FinalMessage);
        Assert.Equal(7, result.Turns);
        Assert.Contains(model.Histories[3], m => m.Role == AgentRole.User && m.Content!.Contains("完全相同的状态变更调用「click_point」"));
    }

    [Fact]
    public async Task ConsecutiveObservationOnlyTurns_GetSpecificNoProgressReminder()
    {
        var registry = new ToolRegistry();
        registry.Register(ToolSchemas.Define("see_screen", "observe", ToolRisk.ReadOnly), new NoopExecutor());
        var model = new ScriptedModel(
            ToolTurn("see_screen", new { }, "c1"),
            ToolTurn("see_screen", new { }, "c2"),
            new AgentTurn("完成", Array.Empty<ToolCall>(), "fake"));
        var loop = new AgentLoop(model, registry, new ToolScheduler(registry));

        var result = await loop.RunAsync("system", "observe", default);

        Assert.Equal("完成", result.FinalMessage);
        Assert.Contains(model.Histories[2], m => m.Role == AgentRole.User && m.Content!.Contains("只调用只读观察工具"));
    }

    [Fact]
    public async Task ConsecutiveReadOnlyDataCalls_DoNotGetObservationReminder()
    {
        var registry = new ToolRegistry();
        registry.Register(ToolSchemas.Define("echo", "echo text", ToolRisk.ReadOnly, ("text", "string", "text", true)), new EchoExecutor());
        var model = new ScriptedModel(
            ToolTurn("echo", new { text = "first" }, "c1"),
            ToolTurn("echo", new { text = "second" }, "c2"),
            new AgentTurn("完成", Array.Empty<ToolCall>(), "fake"));
        var loop = new AgentLoop(model, registry, new ToolScheduler(registry));

        await loop.RunAsync("system", "read two values", default);

        Assert.DoesNotContain(model.Histories[2], m => m.Content?.Contains("只调用只读观察工具") == true);
    }

    [Fact]
    public void ErrorCode_KeepsOnlyClassificationPrefix()
    {
        Assert.Equal("gui_error", AgentLoop.ErrorCode("gui_error: 坐标不在目标窗口内", ToolOutcome.Failed));
        Assert.Equal("tool_failed", AgentLoop.ErrorCode(null, ToolOutcome.Failed));
    }
}

public class OpenAiAgentClientTests
{
    private sealed class StubHandler(params (int Status, string Body)[] responses) : HttpMessageHandler
    {
        public readonly List<string> Requests = new();
        private int _index;
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Requests.Add(request.Content is null ? "" : await request.Content.ReadAsStringAsync(cancellationToken));
            var (status, body) = responses[Math.Min(_index++, responses.Length - 1)];
            return new HttpResponseMessage((HttpStatusCode)status) { Content = new StringContent(body, Encoding.UTF8, "application/json") };
        }
    }

    private static readonly ToolDefinition Echo = ToolSchemas.Define("echo", "echo text", ToolRisk.ReadOnly, ("text", "string", "text", true));
    private static readonly AgentMessage[] Start = [new(AgentRole.System, "sys"), new(AgentRole.User, "call echo")];

    private static OpenAiAgentClient Client(StubHandler handler, bool auto = true)
        => new(new HttpClient(handler), new AgentModelOptions { BaseUrl = "http://127.0.0.1:9999/v1", ApiKey = "test-local-key", Model = "test-model", MaxTokens = 512, AutoDetectNativeTools = auto });

    private static string NativeTool(string id, string name, string argsJson)
        => JsonSerializer.Serialize(new
        {
            choices = new[] { new { message = new { role = "assistant", content = (string?)null, tool_calls = new[] { new { id, type = "function", function = new { name, arguments = argsJson } } } } } },
            usage = new { prompt_tokens = 11, completion_tokens = 4 }
        });

    private static string ContentResponse(string content)
        => JsonSerializer.Serialize(new { choices = new[] { new { message = new { role = "assistant", content } } }, usage = new { prompt_tokens = 7, completion_tokens = 3 } });

    [Fact]
    public async Task NativeToolCalls_AreParsed_AndRequestCarriesToolsSchema()
    {
        var handler = new StubHandler((200, NativeTool("tc_1", "echo", "{\"text\":\"hey\"}")));
        var client = Client(handler);

        var turn = await client.CompleteAsync(Start, [Echo], default);

        Assert.Equal("native", turn.Transport);
        Assert.Equal("native", client.Transport);
        Assert.Equal("tc_1", Assert.Single(turn.Calls).Id);
        Assert.Equal("echo", turn.Calls[0].Name);
        Assert.Equal("hey", turn.Calls[0].Arguments.GetProperty("text").GetString());
        Assert.Equal(15, turn.PromptTokens + turn.CompletionTokens);
        using var req = JsonDocument.Parse(Assert.Single(handler.Requests));
        Assert.Equal("auto", req.RootElement.GetProperty("tool_choice").GetString());
        Assert.Equal("echo", req.RootElement.GetProperty("tools")[0].GetProperty("function").GetProperty("name").GetString());
        Assert.Equal("object", req.RootElement.GetProperty("tools")[0].GetProperty("function").GetProperty("parameters").GetProperty("type").GetString());
    }

    [Fact]
    public async Task NativeFailure_FallsBackToStrictEnvelope_AndRemembersChoice()
    {
        var handler = new StubHandler(
            (502, "{\"error\":{\"message\":\"all accounts failed\"}}"),
            (200, ContentResponse("{\"tool_calls\":[{\"name\":\"echo\",\"arguments\":{\"text\":\"fallback\"}}]}")),
            (200, ContentResponse("{\"final\":\"done after fallback\"}")));
        var client = Client(handler);

        var first = await client.CompleteAsync(Start, [Echo], default);
        Assert.Equal("json_envelope", first.Transport);
        Assert.Equal("json_envelope", client.Transport);
        Assert.Equal("fallback", Assert.Single(first.Calls).Arguments.GetProperty("text").GetString());

        var second = await client.CompleteAsync(Start, [Echo], default);
        Assert.Empty(second.Calls);
        Assert.Equal("done after fallback", second.Content);
        Assert.Equal(3, handler.Requests.Count);
        using var p1 = JsonDocument.Parse(handler.Requests[0]);
        Assert.True(p1.RootElement.TryGetProperty("tools", out _));
        using var p2 = JsonDocument.Parse(handler.Requests[1]);
        Assert.False(p2.RootElement.TryGetProperty("tools", out _));
        Assert.Equal("json_object", p2.RootElement.GetProperty("response_format").GetProperty("type").GetString());
        Assert.Contains("可用工具", p2.RootElement.GetProperty("messages")[0].GetProperty("content").GetString());
        using var p3 = JsonDocument.Parse(handler.Requests[2]);
        Assert.False(p3.RootElement.TryGetProperty("tools", out _));
    }

    [Fact]
    public async Task StrictEnvelope_ParsesFencedFinal_AndRejectsMalformed()
    {
        var ok = Client(new StubHandler((200, ContentResponse("```json\n{\"final\":\"ok\"}\n```"))), auto: false);
        var turn = await ok.CompleteAsync(Start, [Echo], default);
        Assert.Equal("ok", turn.Content);
        Assert.Empty(turn.Calls);
        Assert.Equal("json_envelope", turn.Transport);

        var bad = Client(new StubHandler((200, ContentResponse("{\"something\":1}"))), auto: false);
        await Assert.ThrowsAsync<AgentProtocolException>(() => bad.CompleteAsync(Start, [Echo], default));
    }

    [Fact]
    public async Task NativePlainTextWithoutToolCalls_StaysNative_NoHiddenSecondRequest()
    {
        // 端点已接受原生 tools 并返回合法文本答复：这是模型选择不调工具，不是"端点不支持"；
        // 不应再发一次付费请求去探测严格信封（E-02）。
        var handler = new StubHandler(
            (200, ContentResponse("I'll start by searching for report files.")),
            (200, ContentResponse("{\"final\":\"unexpected second request\"}")));
        var client = Client(handler);

        var turn = await client.CompleteAsync(Start, [Echo], default);

        Assert.Equal("native", turn.Transport);
        Assert.Equal("native", client.Transport);
        Assert.Empty(turn.Calls);
        Assert.Equal("I'll start by searching for report files.", turn.Content);
        Assert.Single(handler.Requests);
    }

    [Fact]
    public async Task ScreenshotOnlySentOnNextRequestNotSerializedInToolHistory()
    {
        var registry = new ToolRegistry();
        registry.Register(ToolSchemas.Define("see_screen", "see", ToolRisk.ReadOnly), new FakeImage());
        var handler = new StubHandler((200, NativeTool("tc1", "see_screen", "{}")),
            (200, NativeTool("tc2", "missing", "{}")), (200, ContentResponse("ok")));
        var result = await new AgentLoop(Client(handler), registry, new ToolScheduler(registry)).RunAsync("sys", "看屏", default);
        Assert.DoesNotContain("data:image", handler.Requests[0]);
        Assert.Contains("data:image/jpeg;base64,AQID", handler.Requests[1]);
        Assert.DoesNotContain("AQID", handler.Requests[2]);
        Assert.DoesNotContain(result.Transcript, m => m.Jpeg != null || m.Content?.Contains("AQID") == true);
    }

    private sealed class FakeImage : IToolExecutor
    {
        public Task<ToolExecution> ExecuteAsync(ToolCall call, CancellationToken token) =>
            Task.FromResult(new ToolExecution(ToolOutcome.Succeeded, "ok") { Jpeg = [1, 2, 3] });
    }

    [Fact]
    public async Task DeepSeekLengthRetryKeepsNativeProtocolAndDoesNotDispatchPartialArguments()
    {
        const string cut = """{"choices":[{"finish_reason":"length","message":{"tool_calls":[{"function":{"name":"draw_picture","arguments":"{"}}]}}]}""";
        var handler = new StubHandler((200, cut), (200, NativeTool("finish", "echo", "{\"text\":\"done\"}")));
        using var http = new HttpClient(handler);
        var client = new OpenAiAgentClient(http, new AgentModelOptions { MaxTokens = 4096 });
        await Assert.ThrowsAsync<AgentTruncatedException>(() => client.CompleteAsync(Start, [Echo], default));
        Assert.Single(handler.Requests);
        var retry = await client.CompleteAsync(Start, [Echo], default);
        Assert.Equal("finish", Assert.Single(retry.Calls).Id);
        using var json = JsonDocument.Parse(handler.Requests[1]);
        Assert.True(json.RootElement.TryGetProperty("tools", out _));
        Assert.Equal(8192, json.RootElement.GetProperty("max_tokens").GetInt32());
        Assert.Equal("disabled", json.RootElement.GetProperty("thinking").GetProperty("type").GetString());
    }

    [Fact]
    public async Task NativeTurnWithTextToolEnvelopeContinuesInsteadOfReportingJsonAsSuccess()
    {
        var handler = new StubHandler((200, NativeTool("a", "list_windows", "{}")),
            (200, ContentResponse("""{"tool_calls":[{"name":"get_ui_snapshot","arguments":{}}]}""")));
        var client = Client(handler);
        await client.CompleteAsync(Start, [Echo], default);
        var next = await client.CompleteAsync(Start, [Echo], default);
        Assert.Equal("get_ui_snapshot", Assert.Single(next.Calls).Name);
        Assert.Null(next.Content);
    }

    [Fact]
    public async Task NativeConversation_RoundTripsAssistantToolCallsAndToolResults()
    {
        var handler = new StubHandler((200, NativeTool("tc_1", "echo", "{\"text\":\"a\"}")), (200, ContentResponse("final")));
        var client = Client(handler);
        var first = await client.CompleteAsync(Start, [Echo], default);
        var messages = Start.Concat(new[]
        {
            new AgentMessage(AgentRole.Assistant, null, ToolCalls: first.Calls),
            new AgentMessage(AgentRole.Tool, "{\"outcome\":\"Succeeded\"}", ToolCallId: "tc_1", ToolName: "echo")
        }).ToArray();

        var second = await client.CompleteAsync(messages, [Echo], default);

        Assert.Equal("final", second.Content);
        using var req = JsonDocument.Parse(handler.Requests[1]);
        var arr = req.RootElement.GetProperty("messages");
        Assert.Equal("assistant", arr[2].GetProperty("role").GetString());
        Assert.Equal("tc_1", arr[2].GetProperty("tool_calls")[0].GetProperty("id").GetString());
        Assert.Equal("{\"text\":\"a\"}", arr[2].GetProperty("tool_calls")[0].GetProperty("function").GetProperty("arguments").GetString());
        Assert.Equal("tool", arr[3].GetProperty("role").GetString());
        Assert.Equal("tc_1", arr[3].GetProperty("tool_call_id").GetString());
    }
}

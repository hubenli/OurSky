using System.Net.Http;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;

namespace OurSky.Agent;

internal sealed record AgentModelOptions
{
    public string BaseUrl { get; init; } = "https://api.deepseek.com";
    public string ChatCompletionsPath { get; init; } = "/chat/completions";
    public string ApiKey { get; init; } = "";
    public string Model { get; init; } = "deepseek-flash";
    public int MaxTokens { get; init; } = 2048;
    public bool ThinkingEnabled { get; init; }
    public bool AutoDetectNativeTools { get; init; } = true;
    /// <summary>
    /// 端点是否支持原生 OpenAI tools/tool_calls。null=未声明，沿用旧探测；true=直接原生；false=直接 JSON 信封。
    /// 配置声明后不再用"首次无 tool_calls"推断端点能力（模型选择不调工具不是不支持）。
    /// </summary>
    public bool? NativeToolsSupported { get; init; }
}

/// <summary>
/// OpenAI 兼容工具模型客户端。首次请求优先发送原生 tools/tool_calls；若端点不支持/返回不可解析，则自动降级为严格 JSON 工具信封并记住选择。
/// 模型密钥只进 Authorization 头，不写日志/异常。
/// </summary>
internal sealed class OpenAiAgentClient(HttpClient http, AgentModelOptions options) : IAgentModelClient
{
    private enum Mode { Unknown, Native, JsonEnvelope }
    private readonly JsonSerializerOptions _json = new(JsonSerializerDefaults.Web);
    private Mode _mode = Mode.Unknown;
    private int _fallbackSeq;
    private int _responseLimit = options.MaxTokens;

    public string Transport => _mode switch { Mode.Native => "native", Mode.JsonEnvelope => "json_envelope", _ => "unknown" };

    public async Task<AgentTurn> CompleteAsync(IReadOnlyList<AgentMessage> messages, IReadOnlyList<ToolDefinition> tools, CancellationToken token)
    {
        if (_mode == Mode.Native) return await CompleteNativeAsync(messages, tools, token).ConfigureAwait(false);
        if (_mode == Mode.JsonEnvelope) return await CompleteEnvelopeAsync(messages, tools, token).ConfigureAwait(false);

        if (options.NativeToolsSupported == true && tools.Count > 0)
        {
            _mode = Mode.Native;
            return await CompleteNativeAsync(messages, tools, token).ConfigureAwait(false);
        }
        if (options.NativeToolsSupported == false || !options.AutoDetectNativeTools || tools.Count == 0)
        {
            _mode = Mode.JsonEnvelope;
            return await CompleteEnvelopeAsync(messages, tools, token).ConfigureAwait(false);
        }
        try
        {
            var native = await CompleteNativeAsync(messages, tools, token).ConfigureAwait(false);
            // 端点已接受原生 tools 并返回合法响应：即使本次模型直接给出 final（Calls.Count==0）也属于原生模式，
            // 不能把它当成"端点不支持 tools"再发一次付费请求。
            _mode = Mode.Native;
            return native;
        }
        catch (AgentTruncatedException)
        {
            // 模型输出过长与不支持 tools 是两种情况，不应把整套工具再塞进文本重试。
            _mode = Mode.Native;
            throw;
        }
        catch (Exception ex) when (ex is AgentHttpException { Status: 400 or 404 or 422 or 502 } or AgentProtocolException)
        {
            var envelope = await CompleteEnvelopeAsync(messages, tools, token).ConfigureAwait(false);
            _mode = Mode.JsonEnvelope;
            return envelope;
        }
    }

    private Uri Endpoint => new(options.BaseUrl.TrimEnd('/') + "/" + options.ChatCompletionsPath.TrimStart('/'));

    private async Task<(JsonElement Root, string Body)> SendAsync(Dictionary<string, object?> payload, CancellationToken token)
    {
        if (Endpoint.Host.Equals("api.deepseek.com", StringComparison.OrdinalIgnoreCase))
            payload["thinking"] = new { type = options.ThinkingEnabled ? "enabled" : "disabled" };
        payload["max_tokens"] = _responseLimit;
        using var request = new HttpRequestMessage(HttpMethod.Post, Endpoint);
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", options.ApiKey);
        request.Content = new StringContent(JsonSerializer.Serialize(payload, _json), Encoding.UTF8, "application/json");
        using var response = await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, token).ConfigureAwait(false);
        var body = await response.Content.ReadAsStringAsync(token).ConfigureAwait(false);
        if (!response.IsSuccessStatusCode)
            throw new AgentHttpException((int)response.StatusCode, $"模型服务返回 HTTP {(int)response.StatusCode}。");
        try
        {
            using var doc = JsonDocument.Parse(body);
            var root = doc.RootElement.Clone();
            if (root.ValueKind == JsonValueKind.Object && root.TryGetProperty("error", out var error))
                throw new AgentProtocolException("模型服务返回错误信封：" + (error.TryGetProperty("message", out var m) ? m.GetString() : "unknown"));
            return (root, body);
        }
        catch (JsonException) { throw new AgentProtocolException("模型响应不是合法 JSON。"); }
    }

    private async Task<AgentTurn> CompleteNativeAsync(IReadOnlyList<AgentMessage> messages, IReadOnlyList<ToolDefinition> tools, CancellationToken token)
    {
        var nativeMessages = messages.Select(ToNativeMessage).ToList();
        var nativeTools = tools.Select(t => new Dictionary<string, object>
        {
            ["type"] = "function",
            ["function"] = new Dictionary<string, object>
            {
                ["name"] = t.Name,
                ["description"] = t.Description,
                ["parameters"] = t.ParametersSchema ?? ToolSchemas.Object()
            }
        }).ToList();
        var payload = new Dictionary<string, object?>
        {
            ["model"] = options.Model,
            ["messages"] = nativeMessages,
            ["tools"] = nativeTools,
            ["tool_choice"] = "auto",
            ["stream"] = false
        };
        var (root, _) = await SendAsync(payload, token).ConfigureAwait(false);
        var (content, calls, prompt, completion) = ParseTurn(root);
        if (calls.Count == 0 && string.IsNullOrWhiteSpace(content)) throw new AgentProtocolException("模型返回空内容。");
        // 同一段原生对话中模型偶尔把整条工具信封写进 content。只解析独立信封，不提取说明文字中的片段。
        if (calls.Count == 0 && content!.TrimStart().StartsWith('{') &&
            (content.Contains("\"tool_calls\"") || content.Contains("\"final\"")))
            return ParseEnvelope(content, prompt, completion) with { Transport = "native" };
        return new AgentTurn(content, calls, "native", prompt, completion);
    }

    private static object UserContent(AgentMessage m) => m.Jpeg is null ? m.Content ?? "" : new object[]
    {
        new { type = "text", text = m.Content },
        new { type = "image_url", image_url = new { url = "data:image/jpeg;base64," + Convert.ToBase64String(m.Jpeg) } }
    };

    private object ToNativeMessage(AgentMessage m)
    {
        if (m.Role == AgentRole.User) return new { role = "user", content = UserContent(m) };
        if (m.Role == AgentRole.Assistant && m.ToolCalls is { Count: > 0 })
        {
            return new Dictionary<string, object?>
            {
                ["role"] = "assistant",
                ["content"] = m.Content ?? "",
                ["tool_calls"] = m.ToolCalls.Select(c => new Dictionary<string, object>
                {
                    ["id"] = c.Id, ["type"] = "function",
                    ["function"] = new Dictionary<string, object> { ["name"] = c.Name, ["arguments"] = c.Arguments.GetRawText() }
                }).ToList()
            };
        }
        if (m.Role == AgentRole.Tool)
            return new Dictionary<string, object?> { ["role"] = "tool", ["tool_call_id"] = m.ToolCallId, ["name"] = m.ToolName, ["content"] = m.Content ?? "" };
        return new Dictionary<string, object?> { ["role"] = m.Role.ToString().ToLowerInvariant(), ["content"] = m.Content ?? "" };
    }

    private async Task<AgentTurn> CompleteEnvelopeAsync(IReadOnlyList<AgentMessage> messages, IReadOnlyList<ToolDefinition> tools, CancellationToken token)
    {
        var catalog = string.Join("\n", tools.Select(t =>
            $"- {t.Name}: {t.Description}\n  parameters: {(t.ParametersSchema.HasValue ? t.ParametersSchema.Value.GetRawText() : "{\"type\":\"object\"}")}"));
        var system = """
你是 OurSky 的自主工具调用代理。你只能通过真实工具影响电脑，禁止编造工具或结果。只输出一个合法 JSON 对象，不要 Markdown 或解释。
调用一个或多个工具：{"tool_calls":[{"name":"工具名","arguments":{...}}]}。相互独立的只读工具可放同一数组；需要等待结果再决定下一步时下一轮再调用。每次调用必须有 name 和 arguments 对象，参数严格匹配 schema。
任务完成或无需工具时：{"final":"给用户的最终答复"}。
工具结果会以 TOOL_RESULT 开头回传，包含 callId/toolName/outcome/summary/data/error/epoch/timestamp。失败/拒绝/取消是真实信息，应据此调整策略或如实报告，不得假装成功。
""" + "\n可用工具：\n" + catalog;

        var converted = new List<Dictionary<string, object?>>();
        foreach (var m in messages)
        {
            if (m.Role == AgentRole.System)
                converted.Add(new() { ["role"] = "system", ["content"] = string.IsNullOrWhiteSpace(m.Content) ? system : m.Content + "\n\n" + system });
            else if (m.Role == AgentRole.User)
                converted.Add(new() { ["role"] = "user", ["content"] = UserContent(m) });
            else if (m.Role == AgentRole.Assistant && m.ToolCalls is { Count: > 0 })
            {
                var callsJson = JsonSerializer.Serialize(new { tool_calls = m.ToolCalls.Select(c => new { name = c.Name, arguments = c.Arguments }).ToArray() }, _json);
                converted.Add(new() { ["role"] = "assistant", ["content"] = callsJson });
            }
            else if (m.Role == AgentRole.Assistant)
                converted.Add(new() { ["role"] = "assistant", ["content"] = m.Content ?? "" });
            else
                converted.Add(new() { ["role"] = "user", ["content"] = "TOOL_RESULT " + (m.Content ?? "") });
        }
        var payload = new Dictionary<string, object?>
        {
            ["model"] = options.Model,
            ["messages"] = converted,
            ["response_format"] = new Dictionary<string, object> { ["type"] = "json_object" },
            ["stream"] = false
        };
        var (root, _) = await SendAsync(payload, token).ConfigureAwait(false);
        var (content, _, prompt, completion) = ParseTurn(root);
        if (string.IsNullOrWhiteSpace(content)) throw new AgentProtocolException("模型没有返回工具信封或最终答复。");
        return ParseEnvelope(content, prompt, completion);
    }

    private AgentTurn ParseEnvelope(string content, int prompt, int completion)
    {
        var raw = content.Trim();
        if (raw.StartsWith("```", StringComparison.Ordinal))
        {
            var firstBreak = raw.IndexOf('\n');
            if (firstBreak > 0) raw = raw[(firstBreak + 1)..];
            if (raw.EndsWith("```", StringComparison.Ordinal)) raw = raw[..^3];
            raw = raw.Trim();
        }
        try
        {
            using var doc = JsonDocument.Parse(raw);
            var obj = doc.RootElement;
            if (obj.ValueKind != JsonValueKind.Object || obj.EnumerateObject().Count() != 1)
                throw new AgentProtocolException("工具信封须且仅须包含 tool_calls 或 final。");
            if (obj.TryGetProperty("final", out var final) && final.ValueKind == JsonValueKind.String && !string.IsNullOrWhiteSpace(final.GetString()))
                return new AgentTurn(final.GetString(), Array.Empty<ToolCall>(), "json_envelope", prompt, completion);
            if (obj.TryGetProperty("tool_calls", out var callsEl) && callsEl.ValueKind == JsonValueKind.Array && callsEl.GetArrayLength() > 0)
            {
                var calls = new List<ToolCall>();
                var seq = Interlocked.Increment(ref _fallbackSeq);
                var i = 0;
                foreach (var item in callsEl.EnumerateArray())
                {
                    if (item.ValueKind != JsonValueKind.Object || !item.TryGetProperty("name", out var nameEl) || nameEl.ValueKind != JsonValueKind.String || string.IsNullOrWhiteSpace(nameEl.GetString()))
                        throw new AgentProtocolException("JSON 工具信封缺少工具名。");
                    if (!item.TryGetProperty("arguments", out var argsEl) || argsEl.ValueKind != JsonValueKind.Object)
                        throw new AgentProtocolException("JSON 工具信封的 arguments 必须是对象。");
                    calls.Add(new ToolCall($"env_{seq}_{++i}", nameEl.GetString()!, argsEl.Clone()));
                }
                return new AgentTurn(null, calls, "json_envelope", prompt, completion);
            }
            throw new AgentProtocolException("JSON 信封必须是 final 字符串或非空 tool_calls 数组。");
        }
        catch (JsonException) { throw new AgentProtocolException("严格工具信封不是合法 JSON 对象。"); }
    }

    private (string? Content, IReadOnlyList<ToolCall> Calls, int Prompt, int Completion) ParseTurn(JsonElement root)
    {
        try
        {
            if (!root.TryGetProperty("choices", out var choices) || choices.GetArrayLength() == 0) throw new AgentProtocolException("模型响应缺少 choices。");
            if (choices[0].TryGetProperty("finish_reason", out var reason) && reason.ValueKind == JsonValueKind.String && reason.GetString() == "length")
            {
                _responseLimit = Math.Max(_responseLimit, Math.Min(8192, _responseLimit * 2));
                throw new AgentTruncatedException();
            }
            var message = choices[0].GetProperty("message");
            string? content = message.TryGetProperty("content", out var c) && c.ValueKind == JsonValueKind.String ? c.GetString() : null;
            var calls = new List<ToolCall>();
            if (message.TryGetProperty("tool_calls", out var tcs) && tcs.ValueKind == JsonValueKind.Array)
            {
                var n = 0;
                foreach (var tc in tcs.EnumerateArray())
                {
                    var id = tc.TryGetProperty("id", out var idEl) && idEl.ValueKind == JsonValueKind.String && !string.IsNullOrWhiteSpace(idEl.GetString())
                        ? idEl.GetString()! : $"native_{Interlocked.Increment(ref _fallbackSeq)}_{++n}";
                    var fn = tc.GetProperty("function");
                    var name = fn.GetProperty("name").GetString() ?? throw new AgentProtocolException("原生工具调用缺少函数名。");
                    JsonElement args;
                    if (!fn.TryGetProperty("arguments", out var ae) || ae.ValueKind == JsonValueKind.Null) args = JsonDocument.Parse("{}").RootElement.Clone();
                    else if (ae.ValueKind == JsonValueKind.String)
                    {
                        try { using var ad = JsonDocument.Parse(ae.GetString() ?? "{}"); args = ad.RootElement.Clone(); }
                        catch (JsonException) { throw new AgentProtocolException("原生工具调用 arguments 不是合法 JSON。"); }
                    }
                    else args = ae.Clone();
                    if (args.ValueKind != JsonValueKind.Object) throw new AgentProtocolException("原生工具调用 arguments 必须是对象。");
                    calls.Add(new ToolCall(id, name, args));
                }
            }
            int prompt = 0, completion = 0;
            if (root.TryGetProperty("usage", out var usage) && usage.ValueKind == JsonValueKind.Object)
            {
                if (usage.TryGetProperty("prompt_tokens", out var pt) && pt.TryGetInt32(out var p)) prompt = p;
                if (usage.TryGetProperty("completion_tokens", out var ct) && ct.TryGetInt32(out var q)) completion = q;
            }
            return (content, calls, prompt, completion);
        }
        catch (Exception ex) when (ex is InvalidOperationException or KeyNotFoundException or FormatException or JsonException)
        { throw new AgentProtocolException("模型响应结构不完整或格式错误。"); }
    }
}

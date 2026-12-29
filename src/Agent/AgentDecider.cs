using System.IO;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;

namespace OurSky.Agent;

/// <summary>快决策问题类型（对标 Skydive 生态的独立快速判断）：是否该观察、这步完成没、动作危险吗。</summary>
internal enum AgentDecisionKind
{
    ShouldObserve,
    IsDone,
    IsRisky
}

internal sealed record AgentDecisionQuestion(
    AgentDecisionKind Kind,
    string Goal,
    string? ToolName = null,
    JsonElement? ToolArguments = null,
    string? MissingEvidence = null,
    string? ObservationHint = null,
    string? ToolDescription = null);

/// <summary>快决策结果。UsedModel 为 false 表示来自离线启发式；null 决策表示弃权并回退到慢路径。</summary>
internal sealed record AgentDecision(bool Answer, string Reason, bool UsedModel = false);

/// <summary>快决策器抽象。返回 null 表示不判断，调用方按原有行为继续（通常是慢模型）。</summary>
internal interface IAgentDecider
{
    Task<AgentDecision?> DecideAsync(AgentDecisionQuestion question, CancellationToken token);
}

/// <summary>
/// 离线启发式快决策器（S1-B）：不调用模型、确定性、可测。
/// 只对能明确定义的规则给出答案，其余返回 null（交给配置的模型决策器或慢路径）。
/// </summary>
internal sealed class HeuristicAgentDecider : IAgentDecider
{
    private static readonly string[] AmbiguousRiskTools =
    [
        "click_control", "click_point", "press_hotkey", "type_text", "browser_click", "browser_type",
        "write_new_file", "replace_text", "run_python", "run_node", "open_url", "window_state"
    ];

    public Task<AgentDecision?> DecideAsync(AgentDecisionQuestion question, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        return Task.FromResult(Decide(question));
    }

    internal static AgentDecision? Decide(AgentDecisionQuestion question)
    {
        switch (question.Kind)
        {
            case AgentDecisionKind.IsDone:
                return question.MissingEvidence is null
                    ? new AgentDecision(true, "已有完成证据，未见缺失项。")
                    : new AgentDecision(false, question.MissingEvidence);
            case AgentDecisionKind.ShouldObserve:
            {
                if (question.MissingEvidence is null) return new AgentDecision(false, "没有待核验项。");
                var needsObservation = question.MissingEvidence.Contains("尚未", StringComparison.Ordinal)
                    || question.MissingEvidence.Contains("核验", StringComparison.Ordinal)
                    || question.MissingEvidence.Contains("观察", StringComparison.Ordinal);
                return needsObservation
                    ? new AgentDecision(true, question.ObservationHint ?? question.MissingEvidence)
                    : new AgentDecision(false, "缺少的是执行证据，不是观察证据。");
            }
            case AgentDecisionKind.IsRisky:
                return DecideRisk(question);
            default:
                return null;
        }
    }

    private static AgentDecision? DecideRisk(AgentDecisionQuestion question)
    {
        var name = question.ToolName ?? "";
        var args = question.ToolArguments;
        switch (name)
        {
            case "click_control":
            {
                var label = ReadString(args, "name");
                if (GuiToolSet.IsSensitiveLabel(label)) return new AgentDecision(true, $"控件名「{label}」命中敏感动作。");
                return null; // 普通控件是否敏感需要上下文，交给模型或按原风险级别
            }
            case "press_hotkey":
            {
                var chord = ReadString(args, "chord");
                if (GuiToolSet.IsDangerousChord(chord)) return new AgentDecision(true, $"快捷键 {chord} 可能触发提交/删除/关闭等动作。");
                return new AgentDecision(false, "快捷键未命中危险键。");
            }
            case "drag":
            case "scroll":
            case "open_app":
            case "open_folder":
            case "set_caption":
            case "look_at_screen":
            case "mark_screen":
            case "clear_marks":
            case "draw_picture":
            case "mouse_strokes":
                return new AgentDecision(false, "该动作不涉及外部不可逆副作用。");
            default:
                return AmbiguousRiskTools.Contains(name) ? null : new AgentDecision(false, "未登记为危险动作。");
        }
    }

    private static string ReadString(JsonElement? args, string name)
    {
        if (args is not { ValueKind: JsonValueKind.Object } obj) return "";
        return obj.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() ?? "" : "";
    }
}

/// <summary>
/// 带模型兜底的快决策器：先跑离线启发式，弃权时再发一条极短文本问题给模型（不附带截图）。
/// 任何网络/协议/超时错误一律返回 null（回退慢路径），绝不阻塞或改变主循环的失败语义。
/// </summary>
internal sealed class OpenAiAgentDecider(HttpClient http, AgentModelOptions options, IAgentDecider? heuristic = null,
    TimeSpan? timeout = null) : IAgentDecider
{
    private readonly IAgentDecider _heuristic = heuristic ?? new HeuristicAgentDecider();
    private readonly TimeSpan _timeout = timeout is { } t && t > TimeSpan.Zero ? t : TimeSpan.FromSeconds(8);
    private int _modelCalls;
    private int _failures;

    public int ModelCalls => Volatile.Read(ref _modelCalls);
    public int Failures => Volatile.Read(ref _failures);

    public async Task<AgentDecision?> DecideAsync(AgentDecisionQuestion question, CancellationToken token)
    {
        var quick = await _heuristic.DecideAsync(question, token).ConfigureAwait(false);
        if (quick is not null) return quick;

        token.ThrowIfCancellationRequested();
        try
        {
            using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(token);
            timeoutCts.CancelAfter(_timeout);
            Interlocked.Increment(ref _modelCalls);
            var payload = new Dictionary<string, object?>
            {
                ["model"] = options.Model,
                ["messages"] = new object[]
                {
                    new { role = "system", content = SystemPrompt },
                    new { role = "user", content = BuildQuestion(question) }
                },
                ["response_format"] = new Dictionary<string, object> { ["type"] = "json_object" },
                ["max_tokens"] = 120,
                ["temperature"] = 0,
                ["stream"] = false
            };
            if (options.BaseUrl.Contains("api.deepseek.com", StringComparison.OrdinalIgnoreCase))
                payload["thinking"] = new { type = "disabled" };
            using var request = new HttpRequestMessage(HttpMethod.Post, Endpoint);
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", options.ApiKey);
            request.Content = new StringContent(JsonSerializer.Serialize(payload), Encoding.UTF8, "application/json");
            using var response = await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, timeoutCts.Token).ConfigureAwait(false);
            if (!response.IsSuccessStatusCode)
            {
                Interlocked.Increment(ref _failures);
                return null;
            }
            var body = await response.Content.ReadAsStringAsync(timeoutCts.Token).ConfigureAwait(false);
            if (!ParseDecision(body, out var parsed))
            {
                Interlocked.Increment(ref _failures);
                return null;
            }
            return parsed;
        }
        catch (OperationCanceledException) when (!token.IsCancellationRequested)
        {
            Interlocked.Increment(ref _failures);
            return null;
        }
        catch (Exception ex) when (ex is HttpRequestException or JsonException or InvalidOperationException or IOException)
        {
            Interlocked.Increment(ref _failures);
            return null;
        }
    }

    private Uri Endpoint => new(options.BaseUrl.TrimEnd('/') + "/" + options.ChatCompletionsPath.TrimStart('/'));

    private const string SystemPrompt = """
        你只回答一个二元判断问题，供桌面代理快速决策。只输出一个 JSON 对象，键固定为 answer（true/false）和 reason（不超过 40 字中文）。不要输出任何其它内容，不要调用工具。
        判断要保守：不确定时 answer 取 false 或给出理由说明不确定；涉及发送、删除、支付、提交、上传、覆盖、安装等不可逆副作用时 answer 必须为 true。
        """;

    private static string BuildQuestion(AgentDecisionQuestion question)
    {
        var args = question.ToolArguments is { } element ? element.GetRawText() : "";
        if (args.Length > 600) args = args[..600] + "…";
        return question.Kind switch
        {
            AgentDecisionKind.IsDone =>
                $"问题：当前任务是否已经完成？\n任务：{question.Goal}\n缺失证据：{question.MissingEvidence}\n",
            AgentDecisionKind.ShouldObserve =>
                $"问题：现在是否应该先调用观察工具（如 get_ui_snapshot / see_screen / browser_read_page）核验结果？\n任务：{question.Goal}\n缺失证据：{question.MissingEvidence}\n观察提示：{question.ObservationHint}\n",
            AgentDecisionKind.IsRisky =>
                $"问题：这个工具调用是否具有不可逆副作用（发送/删除/支付/提交/上传/覆盖/安装/关闭等），需要用户确认？\n任务：{question.Goal}\n工具：{question.ToolName}\n说明：{question.ToolDescription}\n参数：{args}\n",
            _ => $"问题：是否继续当前任务？\n任务：{question.Goal}\n"
        };
    }

    internal static bool ParseDecision(string body, out AgentDecision? decision)
    {
        decision = null;
        try
        {
            using var doc = JsonDocument.Parse(body);
            var content = doc.RootElement.GetProperty("choices")[0].GetProperty("message").GetProperty("content").GetString();
            if (string.IsNullOrWhiteSpace(content)) return false;
            var trimmed = content.Trim();
            if (trimmed.StartsWith("```", StringComparison.Ordinal))
            {
                var start = trimmed.IndexOf('\n');
                if (start > 0) trimmed = trimmed[(start + 1)..];
                if (trimmed.EndsWith("```", StringComparison.Ordinal)) trimmed = trimmed[..^3];
                trimmed = trimmed.Trim();
            }
            using var obj = JsonDocument.Parse(trimmed);
            var root = obj.RootElement;
            if (root.ValueKind != JsonValueKind.Object) return false;
            if (!root.TryGetProperty("answer", out var answer)) return false;
            bool value;
            if (answer.ValueKind == JsonValueKind.True) value = true;
            else if (answer.ValueKind == JsonValueKind.False) value = false;
            else if (answer.ValueKind == JsonValueKind.String && bool.TryParse(answer.GetString(), out var parsed)) value = parsed;
            else return false;
            var reason = root.TryGetProperty("reason", out var r) && r.ValueKind == JsonValueKind.String ? r.GetString() ?? "" : "";
            decision = new AgentDecision(value, reason.Length > 120 ? reason[..120] : reason, UsedModel: true);
            return true;
        }
        catch (Exception ex) when (ex is JsonException or KeyNotFoundException or InvalidOperationException or IndexOutOfRangeException)
        {
            return false;
        }
    }

    private static AgentDecision? Parse(string body)
        => ParseDecision(body, out var parsed) ? parsed : null;
}

/// <summary>
/// 快决策配置（S1-B）。默认 off（不创建任何决策器，行为完全不变）。
/// OURSKY_AGENT_DECIDER = off | heuristic | openai:&lt;model&gt; | deepseek:&lt;model&gt; | model:&lt;model&gt;
/// 未知值按 off 处理，避免静默产生额外模型调用。
/// </summary>
internal static class AgentDeciderFactory
{
    public const string ModeEnv = "OURSKY_AGENT_DECIDER";
    public const string Off = "off";
    public const string Heuristic = "heuristic";

    public static IAgentDecider? FromEnvironment(HttpClient http, AgentModelOptions options, TimeSpan? timeout = null)
    {
        var raw = Environment.GetEnvironmentVariable(ModeEnv)?.Trim();
        if (string.IsNullOrEmpty(raw) || raw.Equals(Off, StringComparison.OrdinalIgnoreCase)) return null;
        if (raw.Equals(Heuristic, StringComparison.OrdinalIgnoreCase)) return new HeuristicAgentDecider();
        var lower = raw.ToLowerInvariant();
        string? model = null;
        if (lower.StartsWith("openai:", StringComparison.Ordinal)) model = raw[7..].Trim();
        else if (lower.StartsWith("deepseek:", StringComparison.Ordinal)) model = raw[9..].Trim();
        else if (lower.StartsWith("model:", StringComparison.Ordinal)) model = raw[6..].Trim();
        else if (lower == "model" || lower == "openai" || lower == "deepseek") model = "";
        else return null;
        var effective = string.IsNullOrWhiteSpace(model) ? options.Model : model;
        return new OpenAiAgentDecider(http, options with { Model = effective }, new HeuristicAgentDecider(), timeout);
    }
}

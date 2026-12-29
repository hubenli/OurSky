using System.Text.Json;

namespace OurSky.Agent;

/// <summary>工具风险分类：只读可并行；改变状态串行；不可逆需单独确认。</summary>
internal enum ToolRisk
{
    ReadOnly,
    StateChanging,
    Irreversible
}

/// <summary>
/// 工具定义。除名称/说明/风险外：
/// - ParametersSchema 为 null 时表示该工具不约束参数（仅校验必须是 JSON 对象）；
/// - NeedsObservation/ObservationHint 声明动作后必须观察的工具（TaskEvidence 用，不再靠目标关键词猜）；
/// - ProducesDrawing 声明工具会产出可视绘图结果（draw_picture / mouse_strokes）；
/// - Timeout 为该工具单次执行的保护超时（默认由 ToolScheduler 提供 60 秒）。
/// </summary>
internal sealed record ToolDefinition(string Name, string Description, ToolRisk Risk, JsonElement? ParametersSchema = null,
    Func<ToolCall, ToolRisk>? ClassifyRisk = null,
    bool NeedsObservation = false, string? ObservationHint = null, bool ProducesDrawing = false,
    TimeSpan? Timeout = null, bool NonActing = false);

/// <summary>模型的一次工具调用。Arguments 必须是 JSON 对象，由注册表/执行器按 Schema 校验。</summary>
internal sealed record ToolCall(string Id, string Name, JsonElement Arguments);

internal enum ToolOutcome
{
    Succeeded,
    Failed,
    Denied,
    Cancelled,
    Unknown
}

/// <summary>执行器只负责产出结果语义；调用身份/epoch/时间戳由调度器统一封装，保证审计一致。</summary>
internal sealed record ToolExecution(ToolOutcome Outcome, string Summary, JsonElement? Data = null, string? Error = null)
{
    [System.Text.Json.Serialization.JsonIgnore] public byte[]? Jpeg { get; init; }
}

internal interface IToolExecutor
{
    Task<ToolExecution> ExecuteAsync(ToolCall call, CancellationToken token);
}

/// <summary>统一结果信封：携带调用身份、epoch、时间戳，供模型回传与持久审计。</summary>
internal sealed record ToolResult(
    string CallId,
    string ToolName,
    ToolOutcome Outcome,
    string Summary,
    long Epoch,
    DateTimeOffset Timestamp,
    JsonElement? Data = null,
    string? Error = null)
{
    [System.Text.Json.Serialization.JsonIgnore] public byte[]? Jpeg { get; init; }
}

internal sealed record AgentProgress(string Message, long Epoch);

/// <summary>AgentLoop 的上下文预算：单条工具结果与工具结果历史总量都有上限，超限时裁剪并保留关键信息。</summary>
internal sealed record AgentLoopLimits
{
    public int MaxToolResultChars { get; init; } = 16000;
    public int MaxToolHistoryChars { get; init; } = 160000;
    public int KeepRecentToolResults { get; init; } = 4;
    /// <summary>
    /// 2026-12-28（今日日志复盘）：同一工具连续失败次数上限；只读观察等其他工具成功不会重置它。
    /// 日志显示 click_point/mouse_strokes 失败后夹一次 see_screen 成功就无限重试。
    /// </summary>
    public int MaxConsecutiveToolFailures { get; init; } = 3;
}

/// <summary>进度只经此抽象上报；WPF 侧用 Dispatcher 实现，执行引擎绝不直接触碰 UI 控件。</summary>
internal interface IProgressSink
{
    void Report(AgentProgress progress);
}

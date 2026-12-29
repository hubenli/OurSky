namespace OurSky.Agent;

/// <summary>
/// C-1 动作速度档位（默认 Balanced = 现状，行为不变）：
/// - Deliberate：更慎重——每轮只推进一个状态变更（强制逐条派发），状态变更批次后加稳定等待，重试/聚焦等待更长；
/// - Balanced：现状；
/// - Fast：更快——缩短重试与聚焦等待，其余不变。
/// </summary>
internal enum AgentActionSpeed
{
    Deliberate,
    Balanced,
    Fast
}

/// <summary>
/// C-1 模型速度（默认 Default = 按配置，行为不变）：
/// - Default：沿用 <c>VisionServiceOptions.ThinkingEnabled</c>；
/// - Fastest：工具循环关闭思考（thinking disabled）以减小时延。
/// </summary>
internal enum AgentModelSpeed
{
    Default,
    Fastest
}

/// <summary>
/// C-1 速度档位策略（纯函数 + 环境变量解析；两个开关默认值都等于既有行为，不改变默认）。
/// </summary>
internal static class AgentSpeedPolicy
{
    public const string ActionSpeedEnv = "OURSKY_AGENT_ACTION_SPEED";
    public const string ModelSpeedEnv = "OURSKY_AGENT_MODEL_SPEED";

    /// <summary>当前动作速度档位（运行期读环境变量，未设置 → Balanced）。</summary>
    public static AgentActionSpeed ActionSpeed => ParseAction(Environment.GetEnvironmentVariable(ActionSpeedEnv));

    /// <summary>当前模型速度（运行期读环境变量，未设置 → Default）。</summary>
    public static AgentModelSpeed ModelSpeed => ParseModel(Environment.GetEnvironmentVariable(ModelSpeedEnv));

    public static AgentActionSpeed ParseAction(string? raw) => raw?.Trim().ToLowerInvariant() switch
    {
        "deliberate" or "slow" => AgentActionSpeed.Deliberate,
        "fast" => AgentActionSpeed.Fast,
        _ => AgentActionSpeed.Balanced
    };

    public static AgentModelSpeed ParseModel(string? raw) => raw?.Trim().ToLowerInvariant() switch
    {
        "fastest" or "fast" => AgentModelSpeed.Fastest,
        _ => AgentModelSpeed.Default
    };

    /// <summary>状态变更批次后的稳定等待（毫秒）。Balanced/Fast = 0（不改变现状）。</summary>
    public static int SettleMs(AgentActionSpeed speed) => speed == AgentActionSpeed.Deliberate ? 500 : 0;

    /// <summary>Deliberate 下强制逐条派发（每轮只推进一个状态变更）；其它档位沿用原 dispatch 策略。</summary>
    public static bool ForceSequential(AgentActionSpeed speed) => speed == AgentActionSpeed.Deliberate;

    /// <summary>重试等待缩放：Deliberate ×2，Balanced ×1，Fast ×0.5。</summary>
    public static int ScaleRetryDelay(int baselineMs, AgentActionSpeed speed) => speed switch
    {
        AgentActionSpeed.Deliberate => baselineMs * 2,
        AgentActionSpeed.Fast => Math.Max(1, baselineMs / 2),
        _ => baselineMs
    };

    /// <summary>窗口聚焦重试的等待（毫秒）：默认 120（即原实现），Deliberate 180，Fast 60。</summary>
    public static int FocusRetryDelayMs(AgentActionSpeed speed) => speed switch
    {
        AgentActionSpeed.Deliberate => 180,
        AgentActionSpeed.Fast => 60,
        _ => 120
    };

    /// <summary>窗口聚焦重试次数：默认 8（即原实现），Deliberate 10，Fast 5。</summary>
    public static int FocusRetryAttempts(AgentActionSpeed speed) => speed switch
    {
        AgentActionSpeed.Deliberate => 10,
        AgentActionSpeed.Fast => 5,
        _ => 8
    };

    /// <summary>模型速度对思考开关的影响：Fastest 强制关闭；Default 保持配置。</summary>
    public static bool EffectiveThinking(bool configuredThinking, AgentModelSpeed speed)
        => speed == AgentModelSpeed.Fastest && configuredThinking ? false : configuredThinking;
}

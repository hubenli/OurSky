namespace OurSky.Agent;

/// <summary>
/// 逐条派发策略（S1-D，对标 Freefall 的「命令逐行执行」）：
/// 默认关闭，保持现有「同轮只读并行 / 状态变更串行屏障」行为。
/// 打开 OURSKEY_AGENT_SEQUENTIAL_DISPATCH 后，模型一次返回多个调用时逐条派发：
/// 任一调用非成功即停止后续；任一状态变更调用成功后暂停剩余调用，把新状态交回模型再决定。
/// </summary>
internal sealed class AgentDispatchPolicy
{
    public const string SequentialEnv = "OURSKY_AGENT_SEQUENTIAL_DISPATCH";

    public bool Sequential { get; init; }

    public static AgentDispatchPolicy Default { get; } = new() { Sequential = false };

    public static AgentDispatchPolicy FromEnvironment()
    {
        var raw = Environment.GetEnvironmentVariable(SequentialEnv)?.Trim();
        var enabled = raw is "1" or "true" or "TRUE" or "on" or "ON" or "yes";
        return enabled ? new AgentDispatchPolicy { Sequential = true } : Default;
    }
}

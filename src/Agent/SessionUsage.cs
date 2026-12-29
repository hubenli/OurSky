namespace OurSky.Agent;

/// <summary>
/// C-2 会话用量跟踪：累计本次会话的模型 token 与调用次数（由主窗口在每个任务结束后 Record）。
/// 只统计云端模型返回的 usage；不计算价格，不做持久化。
/// </summary>
internal sealed class SessionUsage
{
    private long _prompt;
    private long _completion;
    private int _modelCalls;

    public long PromptTokens => Interlocked.Read(ref _prompt);
    public long CompletionTokens => Interlocked.Read(ref _completion);
    public long TotalTokens => PromptTokens + CompletionTokens;
    public int ModelCalls => Volatile.Read(ref _modelCalls);

    public void Record(int promptTokens, int completionTokens, int modelCalls = 0)
    {
        if (promptTokens > 0) Interlocked.Add(ref _prompt, promptTokens);
        if (completionTokens > 0) Interlocked.Add(ref _completion, completionTokens);
        if (modelCalls > 0) Interlocked.Add(ref _modelCalls, modelCalls);
    }

    public void Reset()
    {
        Interlocked.Exchange(ref _prompt, 0);
        Interlocked.Exchange(ref _completion, 0);
        Interlocked.Exchange(ref _modelCalls, 0);
    }

    /// <summary>已用预算百分比（0..∞）；预算 ≤0 返回 0。</summary>
    public static double PercentOf(long totalTokens, long budgetTokens)
        => budgetTokens > 0 ? totalTokens * 100.0 / budgetTokens : 0;

    /// <summary>是否到达给定阈值（默认 50%）；预算 ≤0 视为未配置，返回 false。</summary>
    public static bool Crossed(long totalTokens, long budgetTokens, int percent)
        => budgetTokens > 0 && percent > 0 && totalTokens * 100 >= budgetTokens * percent;

    /// <summary>当前已达到的「阈值档位」数（每达到一个 percent 档位加 1）；用于只在跨档时询问。</summary>
    public static int Level(long totalTokens, long budgetTokens, int percent)
        => budgetTokens <= 0 || percent <= 0 ? 0 : (int)Math.Min(99, totalTokens / Math.Max(1, budgetTokens * percent / 100));
}

/// <summary>
/// C-2 用量策略（环境变量）：预算默认 0 = 不启用阈值暂停（默认行为不变），阈值默认 50%。
/// - OURSKY_AGENT_USAGE_BUDGET_TOKENS：会话 token 预算（正整数；未设置/≤0 关闭）。
/// - OURSKY_AGENT_USAGE_PAUSE_PERCENT：达到百分之几时暂停询问（1..100，默认 50）。
/// </summary>
internal static class AgentUsagePolicy
{
    public const string BudgetEnv = "OURSKY_AGENT_USAGE_BUDGET_TOKENS";
    public const string PausePercentEnv = "OURSKY_AGENT_USAGE_PAUSE_PERCENT";

    public static long BudgetTokens
    {
        get
        {
            var raw = Environment.GetEnvironmentVariable(BudgetEnv)?.Trim();
            return long.TryParse(raw, out var value) && value > 0 ? value : 0;
        }
    }

    public static int PausePercent => ParsePercent(Environment.GetEnvironmentVariable(PausePercentEnv));

    public static int ParsePercent(string? raw)
        => int.TryParse(raw?.Trim(), out var value) ? Math.Clamp(value, 1, 100) : 50;
}

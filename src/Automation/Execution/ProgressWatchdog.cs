namespace OurSky.Automation.Execution;

/// <summary>长任务无总步数上限，但不能无限停滞：按最后一次可验证进展计时，超时触发熔断。</summary>
[Obsolete("P2-B2：旧 v1 执行链已冻结，仅受控演示/回退（OURSKY_AGENT_ENGINE=v1）使用；一个版本后删除。新代码请用 v2 工具引擎（AgentLoop/ToolScheduler）。")]
internal sealed class ProgressWatchdog
{
    private readonly TimeSpan _limit;
    private readonly Func<DateTimeOffset> _clock;
    private DateTimeOffset _lastProgress;
    public ProgressWatchdog(TimeSpan limit, Func<DateTimeOffset>? clock = null)
    {
        _limit = limit;
        _clock = clock ?? (() => DateTimeOffset.UtcNow);
        _lastProgress = _clock();
    }
    public TimeSpan StallDuration => _clock() - _lastProgress;
    public void MarkProgress() => _lastProgress = _clock();
    public bool IsStalled => StallDuration >= _limit;
}

using OurSky.Capture;

namespace OurSky.Automation.Execution;

[Obsolete("P2-B2：旧 v1 执行链已冻结，仅受控演示/回退（OURSKY_AGENT_ENGINE=v1）使用；一个版本后删除。新代码请用 v2 工具引擎（AgentLoop/ToolScheduler）。")]
internal sealed record ComputerModelStats(int Calls, long PromptTokens, long CompletionTokens);
[Obsolete("P2-B2：旧 v1 执行链已冻结，仅受控演示/回退（OURSKY_AGENT_ENGINE=v1）使用；一个版本后删除。新代码请用 v2 工具引擎（AgentLoop/ToolScheduler）。")]
internal sealed record ComputerDecision(string Status, string Message, ComputerStep[]? Steps = null, double? X = null, double? Y = null,
    double? EndX = null, double? EndY = null);
[Obsolete("P2-B2：旧 v1 执行链已冻结，仅受控演示/回退（OURSKY_AGENT_ENGINE=v1）使用；一个版本后删除。新代码请用 v2 工具引擎（AgentLoop/ToolScheduler）。")]
internal sealed record ComputerTarget(ComputerStep Step, AppWindow? Window, int X, int Y, string Control,
    bool Sensitive, DesktopTask? Launch = null, IntPtr Focus = 0, int[]? ElementId = null, int EndX = 0, int EndY = 0);
[Obsolete("P2-B2：旧 v1 执行链已冻结，仅受控演示/回退（OURSKY_AGENT_ENGINE=v1）使用；一个版本后删除。新代码请用 v2 工具引擎（AgentLoop/ToolScheduler）。")]
internal interface IComputerPlanner
{
    ComputerModelStats Stats => new(0, 0, 0);
    void ResetStats() { }
    Task<ComputerDecision> PlanAsync(string instruction, CaptureFrame? frame, CancellationToken token);
    Task<ComputerDecision> CheckAsync(string instruction, ComputerStep[] steps, int next, CaptureFrame frame, CancellationToken token);

    /// <summary>目标冻结，只重写尚未派发的剩余步骤；默认实现让不支持重规划的规划器安全失败。</summary>
    Task<ComputerDecision> ReplanAsync(string instruction, IReadOnlyList<ComputerStep> completed,
        IReadOnlyList<ComputerStep> remaining, CaptureFrame frame, string reason, CancellationToken token)
        => Task.FromResult(new ComputerDecision("blocked", "当前规划器不支持剩余步骤重规划。"));
}
[Obsolete("P2-B2：旧 v1 执行链已冻结，仅受控演示/回退（OURSKY_AGENT_ENGINE=v1）使用；一个版本后删除。新代码请用 v2 工具引擎（AgentLoop/ToolScheduler）。")]
internal interface IComputerDriver
{
    Task<bool> PresentAsync(ComputerStep step, bool allowLaunch, CancellationToken token);
    Task<ComputerTarget> BindAsync(ComputerStep step, ComputerDecision position, CaptureFrame frame, CancellationToken token);
    Task DispatchAsync(ComputerTarget target, CancellationToken token);
}

/// <summary>目标需重新定位。只允许在本步尚未派发时抛出。</summary>
[Obsolete("P2-B2：旧 v1 执行链已冻结，仅受控演示/回退（OURSKY_AGENT_ENGINE=v1）使用；一个版本后删除。新代码请用 v2 工具引擎（AgentLoop/ToolScheduler）。")]
internal sealed class TargetRecheckException(string message, bool obscured = false) : InvalidOperationException(message)
{
    public bool Obscured { get; } = obscured;
}

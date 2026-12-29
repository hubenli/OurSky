namespace OurSky.Automation.Authorization;

using OurSky.Sessions;

[Obsolete("P2-B2：旧 v1 执行链已冻结，仅受控演示/回退（OURSKY_AGENT_ENGINE=v1）使用；一个版本后删除。新代码请用 v2 工具引擎（AgentLoop/ToolScheduler）。")]
public enum ActionKind
{
    Click = 0,
    Scroll = 1,
    TypeText = 2,
    Hotkey = 3,
    Unknown = 99
}

[Obsolete("P2-B2：旧 v1 执行链已冻结，仅受控演示/回退（OURSKY_AGENT_ENGINE=v1）使用；一个版本后删除。新代码请用 v2 工具引擎（AgentLoop/ToolScheduler）。")]
public enum ActionSensitivity
{
    Ordinary = 0,
    /// <summary>发送、删除等：任务授权不能代替，须单独确认。</summary>
    Sensitive = 1
}

/// <summary>确认来源。只有界面点击可以确认敏感步骤；语音与快捷键不行。</summary>
[Obsolete("P2-B2：旧 v1 执行链已冻结，仅受控演示/回退（OURSKY_AGENT_ENGINE=v1）使用；一个版本后删除。新代码请用 v2 工具引擎（AgentLoop/ToolScheduler）。")]
public enum ConfirmationChannel
{
    UiClick = 0,
    Voice = 1,
    Keyboard = 2
}

/// <summary>敏感步骤的入口（按钮、菜单、Delete 键），都进入同一确认流程。</summary>
[Obsolete("P2-B2：旧 v1 执行链已冻结，仅受控演示/回退（OURSKY_AGENT_ENGINE=v1）使用；一个版本后删除。新代码请用 v2 工具引擎（AgentLoop/ToolScheduler）。")]
public enum SensitiveEntryPoint
{
    Button = 0,
    Menu = 1,
    DeleteKey = 2,
    EquivalentHotkey = 3
}

[Obsolete("P2-B2：旧 v1 执行链已冻结，仅受控演示/回退（OURSKY_AGENT_ENGINE=v1）使用；一个版本后删除。新代码请用 v2 工具引擎（AgentLoop/ToolScheduler）。")]
public sealed record PlannedAction(
    int StepIndex,
    ActionKind Kind,
    ActionSensitivity Sensitivity,
    string TargetDescription,
    string? InputPayload,
    string ExpectedResult);

[Obsolete("P2-B2：旧 v1 执行链已冻结，仅受控演示/回退（OURSKY_AGENT_ENGINE=v1）使用；一个版本后删除。新代码请用 v2 工具引擎（AgentLoop/ToolScheduler）。")]
public sealed record ActionPlan(
    TaskId TaskId,
    SessionId SessionId,
    string Goal,
    string TargetApplication,
    IReadOnlyList<PlannedAction> Steps,
    int PlanVersion = 1);

[Obsolete("P2-B2：旧 v1 执行链已冻结，仅受控演示/回退（OURSKY_AGENT_ENGINE=v1）使用；一个版本后删除。新代码请用 v2 工具引擎（AgentLoop/ToolScheduler）。")]
public sealed record TaskAuthorization(
    TaskId TaskId,
    DateTimeOffset GrantedAt,
    string PlanFingerprint);

[Obsolete("P2-B2：旧 v1 执行链已冻结，仅受控演示/回退（OURSKY_AGENT_ENGINE=v1）使用；一个版本后删除。新代码请用 v2 工具引擎（AgentLoop/ToolScheduler）。")]
public sealed record SensitiveConfirmation(
    TaskId TaskId,
    int StepIndex,
    string ObjectSummary,
    string ContentSummary,
    string ConsequenceSummary,
    DateTimeOffset GrantedAt,
    ConfirmationChannel Channel = ConfirmationChannel.UiClick,
    string? PlanFingerprint = null);

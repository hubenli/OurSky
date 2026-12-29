namespace OurSky.Automation.Authorization;

using OurSky.Sessions;

/// <summary>评估动作后果、绑定计划；普通步骤靠任务授权，敏感步骤须单独确认。</summary>
[Obsolete("P2-B2：旧 v1 执行链已冻结，仅受控演示/回退（OURSKY_AGENT_ENGINE=v1）使用；一个版本后删除。新代码请用 v2 工具引擎（AgentLoop/ToolScheduler）。")]
public interface IAuthorizationService
{
    string ComputePlanFingerprint(ActionPlan plan);
    TaskAuthorization? GetTaskAuthorization(TaskId taskId);
    void GrantTaskAuthorization(ActionPlan plan);
    void RevokeTaskAuthorization(TaskId taskId);

    bool CanExecuteOrdinaryStep(TaskId taskId, PlannedAction step, string currentPlanFingerprint);
    bool CanExecuteSensitiveStep(TaskId taskId, PlannedAction step, SensitiveConfirmation? confirmation);

    void RecordSensitiveConfirmation(SensitiveConfirmation confirmation);
    void InvalidateSensitiveConfirmation(TaskId taskId, int stepIndex);
}

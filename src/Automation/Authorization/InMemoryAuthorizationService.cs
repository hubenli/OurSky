namespace OurSky.Automation.Authorization;

using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using OurSky.Sessions;

[Obsolete("P2-B2：旧 v1 执行链已冻结，仅受控演示/回退（OURSKY_AGENT_ENGINE=v1）使用；一个版本后删除。新代码请用 v2 工具引擎（AgentLoop/ToolScheduler）。")]
public sealed class InMemoryAuthorizationService : IAuthorizationService
{
    private readonly Dictionary<TaskId, TaskAuthorization> _taskAuth = new();
    private readonly Dictionary<(TaskId, int), SensitiveConfirmation> _sensitive = new();
    private readonly object _gate = new();

    /// <summary>指纹覆盖计划版本、目标应用、目标、内容和步骤。</summary>
    public string ComputePlanFingerprint(ActionPlan plan)
    {
        var canonical = new
        {
            plan.PlanVersion,
            Task = plan.TaskId.Value,
            plan.TargetApplication,
            plan.Goal,
            Steps = plan.Steps.Select(s => new
            {
                s.StepIndex,
                Kind = s.Kind.ToString(),
                Sensitivity = s.Sensitivity.ToString(),
                s.TargetDescription,
                s.InputPayload,
                s.ExpectedResult
            }).ToArray()
        };
        var json = JsonSerializer.Serialize(canonical);
        var hash = SHA256.HashData(Encoding.UTF8.GetBytes(json));
        return Convert.ToHexString(hash);
    }

    public TaskAuthorization? GetTaskAuthorization(TaskId taskId)
    {
        lock (_gate) return _taskAuth.TryGetValue(taskId, out var a) ? a : null;
    }

    public void GrantTaskAuthorization(ActionPlan plan)
    {
        lock (_gate)
        {
            _taskAuth[plan.TaskId] = new TaskAuthorization(
                plan.TaskId,
                DateTimeOffset.UtcNow,
                ComputePlanFingerprint(plan));

            // 重新授权时旧的敏感确认一律作废
            foreach (var key in _sensitive.Keys.Where(k => k.Item1 == plan.TaskId).ToList())
            {
                _sensitive.Remove(key);
            }
        }
    }

    public void RevokeTaskAuthorization(TaskId taskId)
    {
        lock (_gate)
        {
            _taskAuth.Remove(taskId);
            foreach (var key in _sensitive.Keys.Where(k => k.Item1 == taskId).ToList())
            {
                _sensitive.Remove(key);
            }
        }
    }

    public bool CanExecuteOrdinaryStep(TaskId taskId, PlannedAction step, string currentPlanFingerprint)
    {
        if (step.Sensitivity != ActionSensitivity.Ordinary) return false;
        lock (_gate)
        {
            return _taskAuth.TryGetValue(taskId, out var auth)
                   && auth.PlanFingerprint == currentPlanFingerprint;
        }
    }

    public bool CanExecuteSensitiveStep(TaskId taskId, PlannedAction step, SensitiveConfirmation? confirmation)
    {
        if (step.Sensitivity != ActionSensitivity.Sensitive) return false;
        if (confirmation is null) return false;
        if (confirmation.Channel != ConfirmationChannel.UiClick) return false;
        return confirmation.TaskId == taskId && confirmation.StepIndex == step.StepIndex;
    }

    public void RecordSensitiveConfirmation(SensitiveConfirmation confirmation)
    {
        if (confirmation.Channel != ConfirmationChannel.UiClick)
        {
            // 语音或键盘不能形成敏感确认
            return;
        }

        lock (_gate) _sensitive[(confirmation.TaskId, confirmation.StepIndex)] = confirmation;
    }

    /// <summary>
    /// 取出并消费一次界面确认。确认必须与当前计划指纹、步骤一致；消费后即失效，双击不会执行两次。
    /// </summary>
    public bool TryConsumeSensitiveConfirmation(TaskId taskId, PlannedAction step, string currentPlanFingerprint)
    {
        if (step.Sensitivity != ActionSensitivity.Sensitive) return false;
        lock (_gate)
        {
            var key = (taskId, step.StepIndex);
            if (!_sensitive.TryGetValue(key, out var c)) return false;
            _sensitive.Remove(key);
            if (c.Channel != ConfirmationChannel.UiClick) return false;
            if (c.PlanFingerprint is not null && c.PlanFingerprint != currentPlanFingerprint) return false;
            if (!_taskAuth.TryGetValue(taskId, out var auth) || auth.PlanFingerprint != currentPlanFingerprint) return false;
            return true;
        }
    }

    public bool HasPendingSensitiveConfirmation(TaskId taskId, int stepIndex)
    {
        lock (_gate) return _sensitive.ContainsKey((taskId, stepIndex));
    }

    public void InvalidateSensitiveConfirmation(TaskId taskId, int stepIndex)
    {
        lock (_gate) _sensitive.Remove((taskId, stepIndex));
    }
}

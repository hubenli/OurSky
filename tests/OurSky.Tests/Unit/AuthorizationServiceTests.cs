// P2-B2 过渡：旧 v1 执行链已标 [Obsolete]，本版本保留（一个版本后随旧链删除代码与测试）。届时移除本抑制。
#pragma warning disable CS0618
using OurSky.Automation.Authorization;
using OurSky.Sessions;
using Xunit;

namespace OurSky.Tests.Unit;

public class AuthorizationServiceTests
{
    [Fact]
    public void OrdinaryStep_RequiresMatchingFingerprint()
    {
        var sut = new InMemoryAuthorizationService();
        var taskId = TaskId.New();
        var plan = new ActionPlan(
            taskId,
            SessionId.New(),
            "demo",
            "notepad",
            new[]
            {
                new PlannedAction(0, ActionKind.Click, ActionSensitivity.Ordinary, "btn", null, "clicked")
            });

        sut.GrantTaskAuthorization(plan);
        var fp = sut.ComputePlanFingerprint(plan);
        Assert.True(sut.CanExecuteOrdinaryStep(taskId, plan.Steps[0], fp));
        Assert.False(sut.CanExecuteOrdinaryStep(taskId, plan.Steps[0], "tampered"));
    }

    [Fact]
    public void SensitiveStep_RequiresDedicatedConfirmation()
    {
        var sut = new InMemoryAuthorizationService();
        var taskId = TaskId.New();
        var step = new PlannedAction(
            1,
            ActionKind.Click,
            ActionSensitivity.Sensitive,
            "send",
            null,
            "sent");

        Assert.False(sut.CanExecuteSensitiveStep(taskId, step, null));

        var conf = new SensitiveConfirmation(
            taskId,
            1,
            "form",
            "hello",
            "will send",
            DateTimeOffset.UtcNow);
        Assert.True(sut.CanExecuteSensitiveStep(taskId, step, conf));
    }
}

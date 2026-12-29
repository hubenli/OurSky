// P2-B2 过渡：旧 v1 执行链已标 [Obsolete]，本版本保留（一个版本后随旧链删除代码与测试）。届时移除本抑制。
#pragma warning disable CS0618
using OurSky.Annotations;
using OurSky.Automation.Authorization;
using OurSky.Sessions;
using OurSky.Vision;
using Xunit;

namespace OurSky.Tests.Unit;

public class VisionResponseValidatorTests
{
    [Fact]
    public void ValidLocate_Passes()
    {
        var resp = new VisionResponse(
            TurnId.New(),
            new VisionAnswer("ok", false),
            new[] { new AnnotationRect("a", "A", 10, 10, 40, 20, AnnotationCoordinateUnit.ImagePixels) },
            Plan: null,
            IsComplete: true);
        Assert.True(VisionResponseValidator.Validate(resp).IsValid);
    }

    [Fact]
    public void OobAnnotation_Rejected()
    {
        var resp = new VisionResponse(
            TurnId.New(),
            new VisionAnswer("bad", false),
            new[] { new AnnotationRect("a", "A", -50000, 0, 10, 10, AnnotationCoordinateUnit.ImagePixels) },
            Plan: null,
            IsComplete: true);
        var v = VisionResponseValidator.Validate(resp);
        Assert.False(v.IsValid);
        Assert.Equal("annotation_out_of_range", v.Reason);
    }

    [Fact]
    public void BlankResponse_Rejected()
    {
        var resp = new VisionResponse(TurnId.New(), null, null, null, true);
        var v = VisionResponseValidator.Validate(resp);
        Assert.False(v.IsValid);
        Assert.Equal("empty_json_or_blank_response", v.Reason);
    }

    [Fact]
    public void UnknownAction_Rejected()
    {
        var plan = new ActionPlan(
            TaskId.New(),
            SessionId.New(),
            "g",
            "app",
            new[] { new PlannedAction(1, ActionKind.Unknown, ActionSensitivity.Ordinary, "t", null, "c") });
        var resp = new VisionResponse(TurnId.New(), new VisionAnswer("x", false), null, plan, true);
        var v = VisionResponseValidator.Validate(resp);
        Assert.False(v.IsValid);
        Assert.Equal("plan_unknown_action", v.Reason);
    }

    [Fact]
    public void MissingConsequence_Rejected()
    {
        var plan = new ActionPlan(
            TaskId.New(),
            SessionId.New(),
            "g",
            "app",
            new[] { new PlannedAction(1, ActionKind.Click, ActionSensitivity.Ordinary, "t", null, "") });
        var resp = new VisionResponse(TurnId.New(), new VisionAnswer("x", false), null, plan, true);
        var v = VisionResponseValidator.Validate(resp);
        Assert.False(v.IsValid);
        Assert.Equal("plan_missing_consequence", v.Reason);
    }

    [Fact]
    public void IncompleteResponse_Rejected()
    {
        var resp = new VisionResponse(
            TurnId.New(),
            new VisionAnswer("可能被截断的答复", false),
            null,
            null,
            IsComplete: false,
            FinishReason: "length");
        var v = VisionResponseValidator.Validate(resp);
        Assert.False(v.IsValid);
        Assert.Equal("response_incomplete", v.Reason);
    }

    [Fact]
    public void EmptyAnswerText_Rejected()
    {
        var resp = new VisionResponse(TurnId.New(), new VisionAnswer("   ", false), null, null, true);
        var v = VisionResponseValidator.Validate(resp);
        Assert.False(v.IsValid);
        Assert.Equal("answer_missing_text", v.Reason);
    }
}

// P2-B2 过渡：旧 v1 执行链已标 [Obsolete]，本版本保留（一个版本后随旧链删除代码与测试）。届时移除本抑制。
#pragma warning disable CS0618
namespace OurSky.Vision;

using OurSky.Annotations;
using OurSky.Automation.Authorization;

/// <summary>
/// 校验模型返回的字段、范围与后果说明；无效响应不得进入可执行路径（C3.3）。
/// </summary>
public static class VisionResponseValidator
{
    public const double MaxImageCoord = 16384;

    public sealed record ValidationResult(bool IsValid, string? Reason);

    public static ValidationResult Validate(VisionResponse response)
    {
        if (!response.IsComplete)
        {
            return new(false, "response_incomplete");
        }

        if (response.Answer is not null && string.IsNullOrWhiteSpace(response.Answer.VisibleText))
        {
            return new(false, "answer_missing_text");
        }

        if (response.Annotations is { Count: > 0 })
        {
            foreach (var rect in response.Annotations)
            {
                if (string.IsNullOrWhiteSpace(rect.TargetDescription) && string.IsNullOrWhiteSpace(rect.Label))
                {
                    return new(false, "annotation_missing_label");
                }

                if (double.IsNaN(rect.X) || double.IsNaN(rect.Y)
                    || double.IsNaN(rect.Width) || double.IsNaN(rect.Height)
                    || double.IsInfinity(rect.X) || double.IsInfinity(rect.Y)
                    || double.IsInfinity(rect.Width) || double.IsInfinity(rect.Height))
                {
                    return new(false, "annotation_non_finite");
                }

                if (rect.Width <= 0 || rect.Height <= 0)
                {
                    return new(false, "annotation_non_positive_size");
                }

                if (rect.Unit == AnnotationCoordinateUnit.ImagePixels)
                {
                    if (rect.X < -MaxImageCoord || rect.Y < -MaxImageCoord
                        || rect.X + rect.Width > MaxImageCoord * 2
                        || rect.Y + rect.Height > MaxImageCoord * 2)
                    {
                        return new(false, "annotation_out_of_range");
                    }
                }
            }
        }

        if (response.Plan is not null)
        {
            var plan = response.Plan;
            if (string.IsNullOrWhiteSpace(plan.Goal))
            {
                return new(false, "plan_missing_goal");
            }

            if (plan.Steps is null || plan.Steps.Count == 0)
            {
                return new(false, "plan_empty_or_truncated");
            }

            var seen = new HashSet<int>();
            foreach (var step in plan.Steps)
            {
                if (step.StepIndex < 1)
                {
                    return new(false, "plan_bad_step_index");
                }

                if (!seen.Add(step.StepIndex))
                {
                    return new(false, "plan_duplicate_step_index");
                }

                if (step.Kind == ActionKind.Unknown)
                {
                    return new(false, "plan_unknown_action");
                }

                if (string.IsNullOrWhiteSpace(step.TargetDescription))
                {
                    return new(false, "plan_missing_target");
                }

                if (string.IsNullOrWhiteSpace(step.ExpectedResult))
                {
                    return new(false, "plan_missing_consequence");
                }
            }
        }

        if (response.Answer is null && response.Annotations is null && response.Plan is null)
        {
            return new(false, "empty_json_or_blank_response");
        }

        return new(true, null);
    }
}

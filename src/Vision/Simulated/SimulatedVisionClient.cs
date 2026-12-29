// P2-B2 过渡：旧 v1 执行链已标 [Obsolete]，本版本保留（一个版本后随旧链删除代码与测试）。届时移除本抑制。
#pragma warning disable CS0618
namespace OurSky.Vision.Simulated;

using OurSky.Annotations;
using OurSky.Automation.Authorization;
using OurSky.Sessions;
using OurSky.Vision;

/// <summary>
/// P3 入口：模拟协议客户端。不发网、不计费；用于验证请求字段、单帧约束、标注与计划预览形状。
/// 不代表真实 DeepSeek 基线。
/// </summary>
public sealed class SimulatedVisionClient : IVisionClient
{
    public Task<VisionResponse> AskAsync(VisionRequest request, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();

        var text = request.UserText ?? string.Empty;
        var hasImage = request.PngOrJpegImageBytes is { Length: > 0 };

        // F3 注入：空白 / 畸形 / 越界 / 未知动作 —— 供校验器拒绝
        if (LooksLikeInjectBlank(text))
        {
            return Task.FromResult(new VisionResponse(
                request.TurnId,
                Answer: null,
                Annotations: null,
                Plan: null,
                IsComplete: true));
        }

        if (LooksLikeInjectOob(text))
        {
            return Task.FromResult(new VisionResponse(
                request.TurnId,
                new VisionAnswer("（模拟·注入）越界框", NeedsClarification: false),
                new[]
                {
                    new AnnotationRect("oob", "越界", -50000, -50000, 10, 10, AnnotationCoordinateUnit.ImagePixels)
                },
                Plan: null,
                IsComplete: true));
        }

        if (LooksLikeInjectUnknownAction(text))
        {
            var taskId = TaskId.New();
            var plan = new ActionPlan(
                taskId,
                request.SessionId,
                Goal: text,
                TargetApplication: "模拟应用",
                Steps: new[]
                {
                    new PlannedAction(1, ActionKind.Unknown, ActionSensitivity.Ordinary, "?", null, "未知")
                });
            return Task.FromResult(new VisionResponse(
                request.TurnId,
                new VisionAnswer("（模拟·注入）未知动作计划", NeedsClarification: false),
                Annotations: null,
                plan,
                IsComplete: true));
        }

        if (LooksLikeInjectTruncatedPlan(text))
        {
            var taskId = TaskId.New();
            var plan = new ActionPlan(
                taskId,
                request.SessionId,
                Goal: text,
                TargetApplication: "模拟应用",
                Steps: new[]
                {
                    new PlannedAction(1, ActionKind.Click, ActionSensitivity.Ordinary, "按钮", null, "")
                });
            return Task.FromResult(new VisionResponse(
                request.TurnId,
                new VisionAnswer("（模拟·注入）截断计划", NeedsClarification: false),
                Annotations: null,
                plan,
                IsComplete: true));
        }

        // 纯文字改写：不带图
        if (LooksLikeRewrite(text))
        {
            return Task.FromResult(new VisionResponse(
                request.TurnId,
                new VisionAnswer($"（模拟·纯文字）已改写：{text}", NeedsClarification: false),
                Annotations: null,
                Plan: null,
                IsComplete: true));
        }

        // 讲解 / 只指出：可有标注，绝不带计划
        if (LooksLikeExplainOnly(text))
        {
            if (LooksLikeLocate(text))
            {
                return Locate(request, hasImage, text, forceNoPlan: true);
            }

            var answer = hasImage
                ? "（模拟·讲解）根据当前画面：状态可读；仅说明，不执行任何动作。"
                : "（模拟·讲解）未附带图像，仅根据文字说明。不执行任何动作。";
            return Task.FromResult(new VisionResponse(
                request.TurnId,
                new VisionAnswer(answer, NeedsClarification: !hasImage && NeedsScreenHint(text)),
                Annotations: null,
                Plan: null,
                IsComplete: true));
        }

        // 定位
        if (LooksLikeLocate(text))
        {
            return Locate(request, hasImage, text, forceNoPlan: true);
        }

        // 计划预览：只生成预览，动作计数恒为零（C3.3）
        if (LooksLikePlan(text))
        {
            var taskId = TaskId.New();
            var plan = new ActionPlan(
                taskId,
                request.SessionId,
                Goal: text,
                TargetApplication: "模拟应用",
                Steps: new[]
                {
                    new PlannedAction(1, ActionKind.Click, ActionSensitivity.Ordinary, "模拟按钮", null, "按钮被点击"),
                    new PlannedAction(2, ActionKind.TypeText, ActionSensitivity.Ordinary, "输入框", "hello", "文本已填入"),
                    new PlannedAction(3, ActionKind.Click, ActionSensitivity.Sensitive, "发送", null, "消息已发送")
                });

            return Task.FromResult(new VisionResponse(
                request.TurnId,
                new VisionAnswer("（模拟）已生成计划预览，本阶段不执行。", NeedsClarification: false),
                Annotations: hasImage
                    ? new[] { new AnnotationRect("preview", "预览", 20, 20, 100, 40, AnnotationCoordinateUnit.ImagePixels) }
                    : null,
                plan,
                IsComplete: true));
        }

        // 默认问答
        var defaultAnswer = hasImage
            ? "（模拟）已参考最新单帧作答。未执行任何动作。"
            : "（模拟）纯文字答复。未执行任何动作。";
        return Task.FromResult(new VisionResponse(
            request.TurnId,
            new VisionAnswer(defaultAnswer, NeedsClarification: false),
            Annotations: null,
            Plan: null,
            IsComplete: true));
    }

    private static Task<VisionResponse> Locate(VisionRequest request, bool hasImage, string text, bool forceNoPlan)
    {
        if (!hasImage)
        {
            return Task.FromResult(new VisionResponse(
                request.TurnId,
                new VisionAnswer("（模拟）定位需要当前有效单帧，但请求未附带图像。", NeedsClarification: true),
                Annotations: null,
                Plan: null,
                IsComplete: true));
        }

        var annotations = new List<AnnotationRect>
        {
            new("simulated-target", "模拟目标", 40, 40, 120, 48, AnnotationCoordinateUnit.ImagePixels)
        };

        if (text.Contains("方案", StringComparison.Ordinal) && text.Contains("运行", StringComparison.Ordinal))
        {
            annotations.Add(new AnnotationRect("plan", "方案", 40, 100, 80, 36, AnnotationCoordinateUnit.ImagePixels));
            annotations.Add(new AnnotationRect("run", "运行", 140, 100, 80, 36, AnnotationCoordinateUnit.ImagePixels));
        }

        return Task.FromResult(new VisionResponse(
            request.TurnId,
            new VisionAnswer("（模拟）已给出定位框，未执行任何动作。", NeedsClarification: false),
            annotations,
            Plan: forceNoPlan ? null : null,
            IsComplete: true));
    }

    private static bool LooksLikeRewrite(string text)
        => ContainsAny(text, "改写", "润色", "缩短", "扩写", "上一句");

    private static bool LooksLikeLocate(string text)
        => ContainsAny(text, "标出", "框出", "定位", "找到", "标一下", "指出");

    private static bool LooksLikeExplainOnly(string text)
        => ContainsAny(text, "只指出", "只标", "别点击", "不要点", "别点", "不要执行", "只讲解", "解释一下", "在哪儿", "在哪里");

    private static bool LooksLikePlan(string text)
        => ContainsAny(text, "填好并发送", "步骤", "计划", "帮我点", "执行", "发送");

    private static bool LooksLikeInjectBlank(string text)
        => ContainsAny(text, "注入空白", "空白JSON", "空白 json");

    private static bool LooksLikeInjectOob(string text)
        => ContainsAny(text, "注入越界", "越界框");

    private static bool LooksLikeInjectUnknownAction(string text)
        => ContainsAny(text, "注入未知动作", "未知动作");

    private static bool LooksLikeInjectTruncatedPlan(string text)
        => ContainsAny(text, "注入截断计划", "截断计划");

    private static bool NeedsScreenHint(string text)
        => ContainsAny(text, "屏幕", "画面", "状态", "运行");

    private static bool ContainsAny(string text, params string[] needles)
        => needles.Any(n => text.Contains(n, StringComparison.OrdinalIgnoreCase));
}

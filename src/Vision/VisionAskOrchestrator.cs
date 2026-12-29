// P2-B2 过渡：旧 v1 执行链已标 [Obsolete]，本版本保留（一个版本后随旧链删除代码与测试）。届时移除本抑制。
#pragma warning disable CS0618
namespace OurSky.Vision;

using Microsoft.Extensions.Logging;
using OurSky.Annotations;
using OurSky.Automation.Execution;
using OurSky.Capture;
using OurSky.Diagnostics;
using OurSky.Sessions;

/// <summary>
/// P3：把文字轮次接到视觉客户端。负责是否附带单帧、校验响应、绝不接通执行。
/// </summary>
public sealed class VisionAskOrchestrator
{
    private readonly IVisionClient _vision;
    private readonly ISessionCoordinator _sessions;
    private readonly ITurnPipeline _turns;
    private readonly IScreenCaptureService _capture;
    private readonly ImageRequestGate _imageGate;
    private readonly ActionExecutionCounter _executionCounter;
    private readonly IDiagnosticSink _diagnostics;
    private readonly ILogger<VisionAskOrchestrator> _logger;

    public VisionAskOrchestrator(
        IVisionClient vision,
        ISessionCoordinator sessions,
        ITurnPipeline turns,
        IScreenCaptureService capture,
        ImageRequestGate imageGate,
        ActionExecutionCounter executionCounter,
        IDiagnosticSink diagnostics,
        ILogger<VisionAskOrchestrator> logger)
    {
        _vision = vision;
        _sessions = sessions;
        _turns = turns;
        _capture = capture;
        _imageGate = imageGate;
        _executionCounter = executionCounter;
        _diagnostics = diagnostics;
        _logger = logger;
    }

    public event EventHandler<VisionTurnOutcome>? OutcomeAccepted;
    public event EventHandler<VisionTurnOutcome>? OutcomeDiscarded;

    /// <summary>提交用户文本，走模拟/真实视觉，并尝试采纳结果。</summary>
    public async Task<VisionTurnOutcome> AskAsync(string userText, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(userText))
        {
            throw new ArgumentException("User text is required.", nameof(userText));
        }

        // P5 的已批准任务会使全局计数非零；P3 只约束本次提问期间不得新增派发。
        var executionCountAtStart = _executionCounter.Count;
        var submission = await _turns.SubmitAsync(userText, cancellationToken).ConfigureAwait(false);
        var sessionId = _sessions.CurrentSessionId
            ?? throw new InvalidOperationException("Session is not active.");
        var intent = ClassifyIntent(userText);
        var attachImage = intent.NeedsScreen;
        var source = _sessions.CurrentSource;
        if (attachImage && source is null) throw new InvalidOperationException("当前没有可用的观察画面。");

        CaptureFrame? frame = null;
        ReadOnlyMemory<byte>? imageBytes = null;
        string? mime = null;
        long frameId = 0;

        if (attachImage)
        {
            var allowed = _imageGate.TryRequest(
                hasActiveTask: true,
                hasValidFrame: _capture.HasValidFrame,
                out var deny);

            if (allowed)
            {
                frame = _capture.TryGetLatestFrame();
                if (frame is not null)
                {
                    frameId = frame.FrameId;
                    imageBytes = await Task.Run(() => FrameImageTicket.CreateForFrame(frame, out _),
                        cancellationToken).ConfigureAwait(false);
                    cancellationToken.ThrowIfCancellationRequested();
                    mime = "image/png";
                }
            }
            else
            {
                _logger.LogInformation("Image gate denied: {Reason}", deny);
                _diagnostics.Write(new DiagnosticEvent(
                    "vision.image.denied",
                    ErrorCategory: deny,
                    CorrelationId: submission.TurnId.ToString()));
            }
        }
        else
        {
            // 纯文字：明确不发图
            _ = _imageGate.TryRequest(hasActiveTask: false, hasValidFrame: _capture.HasValidFrame, out _);
        }

        var request = new VisionRequest(
            sessionId,
            submission.TurnId,
            source?.Id ?? new SourceId("text"),
            frameId,
            userText.Trim(),
            imageBytes,
            mime);

        VisionResponse raw;
        try
        {
            raw = await _vision.AskAsync(request, cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Vision client failed for turn {TurnId}", submission.TurnId);
            var fail = new VisionTurnOutcome(
                submission.TurnId,
                $"（视觉失败）{ex.Message}",
                Annotations: null,
                Plan: null,
                Frame: frame,
                RejectedAsInvalid: true,
                RejectionReason: "vision_client_exception",
                Intent: intent,
                ImageAttached: imageBytes is not null,
                ExecutionCount: _executionCounter.Count - executionCountAtStart);
            TryPublish(fail);
            return fail;
        }

        // 先校验原始响应（含 F3 注入的畸形计划），再对讲解意图剥离计划
        var validation = VisionResponseValidator.Validate(raw);
        if (validation.IsValid && intent.ExplanationOnly && raw.Plan is not null)
        {
            raw = raw with { Plan = null };
            _diagnostics.Write(new DiagnosticEvent(
                "vision.plan.stripped_explanation_only",
                CorrelationId: submission.TurnId.ToString()));
        }
        VisionTurnOutcome outcome;
        if (!validation.IsValid)
        {
            _diagnostics.Write(new DiagnosticEvent(
                "vision.response.rejected",
                ErrorCategory: validation.Reason,
                CorrelationId: submission.TurnId.ToString()));

            outcome = new VisionTurnOutcome(
                submission.TurnId,
                $"（已拒绝无效响应：{validation.Reason}）未生成可执行步骤。",
                Annotations: null,
                Plan: null,
                Frame: frame,
                RejectedAsInvalid: true,
                RejectionReason: validation.Reason,
                Intent: intent,
                ImageAttached: imageBytes is not null,
                ExecutionCount: _executionCounter.Count - executionCountAtStart);
        }
        else
        {
            var visible = raw.Answer?.VisibleText
                ?? (raw.Plan is not null ? "（已生成计划预览，本阶段不执行。）" : "（无文字答复）");

            outcome = new VisionTurnOutcome(
                submission.TurnId,
                visible,
                raw.Annotations,
                raw.Plan,
                frame,
                RejectedAsInvalid: false,
                RejectionReason: null,
                Intent: intent,
                ImageAttached: imageBytes is not null,
                ExecutionCount: _executionCounter.Count - executionCountAtStart);
        }

        // 硬约束：P3 提问路径不得派发动作，也不得改变 P5 已累计的计数。
        if (_executionCounter.Count != executionCountAtStart)
        {
            throw new InvalidOperationException("P3 must not execute actions; execution counter changed during Ask.");
        }

        TryPublish(outcome);
        return outcome;
    }

    private void TryPublish(VisionTurnOutcome outcome)
    {
        var reply = new TurnReply(
            outcome.TurnId,
            outcome.VisibleText,
            DateTimeOffset.UtcNow,
            outcome.Annotations,
            outcome.Plan,
            outcome.RejectedAsInvalid,
            outcome.RejectionReason);

        if (_turns.TryAcceptReply(reply))
        {
            OutcomeAccepted?.Invoke(this, outcome);
        }
        else
        {
            OutcomeDiscarded?.Invoke(this, outcome);
        }
    }

    public static UserVisionIntent ClassifyIntent(string text)
    {
        var t = text.Trim();

        // 纯文字改写：不看屏、不带图
        if (ContainsAny(t, "改写", "润色", "缩短", "扩写", "上一句"))
        {
            return new UserVisionIntent(NeedsScreen: false, ExplanationOnly: true, WantsPlan: false, Kind: VisionIntentKind.Rewrite);
        }

        // 讲解/只标：可看屏，但不得触发动作/计划执行
        if (ContainsAny(t, "只指出", "只标", "别点击", "不要点", "别点", "不要执行", "只讲解", "解释一下", "在哪儿", "在哪里"))
        {
            var locate = ContainsAny(t, "标", "框", "指出", "在哪");
            return new UserVisionIntent(
                NeedsScreen: true,
                ExplanationOnly: true,
                WantsPlan: false,
                Kind: locate ? VisionIntentKind.Locate : VisionIntentKind.Explain);
        }

        // 计划预览（仍不执行）
        if (ContainsAny(t, "填好并发送", "步骤", "计划", "帮我点", "执行", "发送"))
        {
            return new UserVisionIntent(NeedsScreen: true, ExplanationOnly: false, WantsPlan: true, Kind: VisionIntentKind.PlanPreview);
        }

        // 定位
        if (ContainsAny(t, "标出", "框出", "定位", "找到", "在哪", "指出", "圈出", "找一下", "找找", "查找", "标记"))
        {
            return new UserVisionIntent(NeedsScreen: true, ExplanationOnly: true, WantsPlan: false, Kind: VisionIntentKind.Locate);
        }

        // 默认：可能需要看屏的问答
        if (ContainsAny(t, "看", "屏幕", "画面", "现在", "状态", "运行", "桌面", "这是什么", "这个是什么", "读屏", "识屏"))
        {
            return new UserVisionIntent(NeedsScreen: true, ExplanationOnly: true, WantsPlan: false, Kind: VisionIntentKind.Explain);
        }

        return new UserVisionIntent(NeedsScreen: false, ExplanationOnly: true, WantsPlan: false, Kind: VisionIntentKind.TextOnly);
    }

    private static bool ContainsAny(string text, params string[] needles)
        => needles.Any(n => text.Contains(n, StringComparison.Ordinal));
}

public enum VisionIntentKind
{
    TextOnly = 0,
    Rewrite = 1,
    Explain = 2,
    Locate = 3,
    PlanPreview = 4
}

public sealed record UserVisionIntent(
    bool NeedsScreen,
    bool ExplanationOnly,
    bool WantsPlan,
    VisionIntentKind Kind);

public sealed record VisionTurnOutcome(
    TurnId TurnId,
    string VisibleText,
    IReadOnlyList<AnnotationRect>? Annotations,
    OurSky.Automation.Authorization.ActionPlan? Plan,
    CaptureFrame? Frame,
    bool RejectedAsInvalid,
    string? RejectionReason,
    UserVisionIntent Intent,
    bool ImageAttached,
    long ExecutionCount);

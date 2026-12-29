// P2-B2 过渡：旧 v1 执行链已标 [Obsolete]，本版本保留（一个版本后随旧链删除代码与测试）。届时移除本抑制。
#pragma warning disable CS0618
namespace OurSky.Vision;

using OurSky.Annotations;
using OurSky.Automation.Authorization;
using OurSky.Sessions;

public sealed record VisionRequest(
    SessionId SessionId,
    TurnId TurnId,
    SourceId SourceId,
    long FrameId,
    string UserText,
    ReadOnlyMemory<byte>? PngOrJpegImageBytes,
    string? ImageMimeType);

public sealed record VisionAnswer(
    string VisibleText,
    bool NeedsClarification);

public sealed record VisionUsage(
    int PromptTokens,
    int CompletionTokens,
    int TotalTokens,
    int PromptCacheHitTokens = 0,
    int PromptCacheMissTokens = 0,
    int ReasoningTokens = 0);

public sealed record VisionResponse(
    TurnId TurnId,
    VisionAnswer? Answer,
    IReadOnlyList<AnnotationRect>? Annotations,
    ActionPlan? Plan,
    bool IsComplete,
    VisionUsage? Usage = null,
    string? ResponseModel = null,
    string? FinishReason = null,
    string? ResponseId = null);

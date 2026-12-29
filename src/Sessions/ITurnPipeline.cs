// P2-B2 过渡：旧 v1 执行链已标 [Obsolete]，本版本保留（一个版本后随旧链删除代码与测试）。届时移除本抑制。
#pragma warning disable CS0618
namespace OurSky.Sessions;

using OurSky.Annotations;
using OurSky.Automation.Authorization;

public sealed record TurnSubmission(
    TurnId TurnId,
    string UserText,
    DateTimeOffset SubmittedAt);

public sealed record TurnReply(
    TurnId TurnId,
    string VisibleText,
    DateTimeOffset ProducedAt,
    IReadOnlyList<AnnotationRect>? Annotations = null,
    ActionPlan? Plan = null,
    bool RejectedAsInvalid = false,
    string? RejectionReason = null);

/// <summary>
/// 用户文字轮次管道：支持模拟延迟/乱序；仅当轮次仍有效时采纳答复（C1.3）。
/// </summary>
public interface ITurnPipeline
{
    event EventHandler<TurnReply>? ReplyAccepted;
    event EventHandler<TurnReply>? ReplyDiscarded;

    Task<TurnSubmission> SubmitAsync(string userText, CancellationToken cancellationToken = default);

    /// <summary>模拟云端延迟后返回；若提交后用户已停止该轮，则丢弃。</summary>
    Task SimulateDelayedReplyAsync(
        TurnId turnId,
        string replyText,
        TimeSpan delay,
        CancellationToken cancellationToken = default);

    /// <summary>立即尝试采纳答复（供测试乱序场景）。</summary>
    bool TryAcceptReply(TurnReply reply);
}

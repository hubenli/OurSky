namespace OurSky.Vision;

/// <summary>
/// 会话内的对话入口：澄清状态留在这里，长期对话上下文交给专门的 <see cref="ConversationContext"/>。
/// 只在内存中保存，不保留音频和截图，会话结束时清空。
/// </summary>
internal sealed class RecentConversation
{
    private readonly ConversationContext _context;
    private Clarification? _pending;

    public RecentConversation() : this(new ConversationContext()) { }

    internal RecentConversation(ConversationContext context) => _context = context;

    internal sealed record Turn(string Question, string Answer);
    internal sealed record Clarification(string Original, Turn[] Replies, string? Browser = null);

    /// <summary>专门存放上下文对话的内存存储。</summary>
    internal ConversationContext Context => _context;

    /// <summary>交给模型的历史：较早对话的摘要（如有）加上最近对话原文。</summary>
    internal Turn[] Turns => [.. _context.ModelHistory().Select(e => new Turn(e.Question, e.Answer))];
    internal bool HasTurns => _context.HasAny || _pending != null;
    internal Clarification? Pending => _pending;

    internal bool Ask(string userText, string question)
    {
        var pending = _pending;
        if (pending != null &&
            (pending.Replies.Length >= 3 || pending.Replies.Any(turn => Normalize(turn.Answer) == Normalize(question))))
        {
            CompleteTask();
            return false;
        }
        _pending = new Clarification(pending?.Original ?? userText,
            [.. pending?.Replies ?? [], new Turn(userText, question)], pending?.Browser);
        return true;
    }

    internal void SelectBrowser(string browser)
    {
        if (_pending is { } pending) _pending = pending with { Browser = browser };
    }

    internal void CompleteTask() => _pending = null;

    private static string Normalize(string value) => string.Concat(value.Where(char.IsLetterOrDigit)).ToLowerInvariant();

    internal void Remember(string question, string answer) => _context.Add(question, answer);

    internal void Clear()
    {
        _context.Clear();
        CompleteTask();
    }
}

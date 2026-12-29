namespace OurSky.Agent;

/// <summary>
/// 执行中改口（1C，对标 Skydive 生态的「用户说话即改当前任务」）：
/// 任务正在执行时收到的新文本，若只是补充/修改要求（如「改成红色」「加上标题」「不要用脚本」），
/// 不取消当前任务，而是把这句话并入正在运行的工具循环，作为下一轮的用户补充指令。
/// 判定保守：含明确动作且不是修订语气的句子仍按新任务处理（走现有 CancelDesktop 路径）。
/// </summary>
internal static class AgentRevisionPolicy
{
    private static readonly string[] StopPhrases =
    [
        "停止", "停止执行", "停止任务", "取消任务", "取消", "停止会话", "关闭麦克风", "关闭语音", "关麦",
        "停一下", "停", "停下", "停下来", "暂停", "暂停一下", "暂停任务", "先暂停",
        "终止", "结束", "结束任务", "别做了", "不做了", "不要做了", "不用做了", "停手", "够了", "算了"
    ];

    private static readonly string[] RevisionMarkers =
    [
        "改成", "改为", "换成", "换回", "改用", "调成", "调整为", "弄成", "设为", "设置成",
        "加上", "再加", "补上", "补充", "顺便", "另外加", "还要加", "再多", "多画", "再画", "再写", "再拖", "再点",
        "不要用", "别用", "不要打开", "别打开", "不要点", "别点", "不要选", "别选",
        "颜色", "字体", "字号", "粗一点", "细一点", "大一点", "小一点"
    ];

    public static bool IsStopPhrase(string text)
        => StopPhrases.Contains(text.Trim().TrimEnd('。', '！', '!', '，', ','), StringComparer.Ordinal);

    /// <summary>该文本是否应作为当前任务的修订/补充，而不是新任务。</summary>
    public static bool IsRevision(string text)
    {
        if (string.IsNullOrWhiteSpace(text) || IsStopPhrase(text)) return false;
        if (text.Length > 120) return false;
        var clauses = TextIntent.SplitClauses(text);
        if (clauses.Length == 0) return false;
        var hasMarker = false;
        foreach (var clause in clauses)
        {
            var marker = RevisionMarkers.Any(w => clause.Contains(w, StringComparison.Ordinal));
            if (marker) { hasMarker = true; continue; }
            // 非修订子句只能是纯否定（补充约束），否则视为新的任务动作。
            if (!TextIntent.IsNegatedClause(clause)) return false;
        }
        return hasMarker;
    }
}

/// <summary>执行中用户补充/修改要求的队列；由主窗口投递，工具循环在每轮模型调用前取出。</summary>
internal sealed class AgentSteering
{
    private readonly object _gate = new();
    private readonly List<AgentSteeringUpdate> _pending = new();

    public void Enqueue(string text) => Enqueue(text, AgentSteeringKind.Revision);

    /// <summary>入队；Question 用于「边听边做」时用户对当前任务提问（下一轮模型作答但不改变目标）。</summary>
    public void Enqueue(string text, AgentSteeringKind kind)
    {
        if (string.IsNullOrWhiteSpace(text)) return;
        lock (_gate) _pending.Add(new AgentSteeringUpdate(text.Trim(), kind));
    }

    public int PendingCount { get { lock (_gate) return _pending.Count; } }

    /// <summary>取出全部待处理修订并清空（兼容旧调用）。</summary>
    public IReadOnlyList<string> Drain()
        => DrainUpdates().Select(update => update.Text).ToArray();

    /// <summary>取出全部待处理项（含类型），供模型循环按「改口 / 提问」分别注入。</summary>
    public IReadOnlyList<AgentSteeringUpdate> DrainUpdates()
    {
        lock (_gate)
        {
            if (_pending.Count == 0) return Array.Empty<AgentSteeringUpdate>();
            var items = _pending.ToArray();
            _pending.Clear();
            return items;
        }
    }
}

/// <summary>执行中用户话语的类型，决定下一轮如何注入模型。</summary>
internal enum AgentSteeringKind
{
    /// <summary>补充/修改当前任务要求。</summary>
    Revision,
    /// <summary>询问当前进度/原因，任务继续。</summary>
    Question
}

internal sealed record AgentSteeringUpdate(string Text, AgentSteeringKind Kind);

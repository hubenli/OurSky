using OurSky.Agent;

namespace OurSky.Desktop;

internal enum CompanionCommandKind
{
    ClearAnnotations,
    CaptionLarger,
    CaptionSmaller,
    CaptionFollowCursor,
    CaptionBelowBar,
    CaptionCenter,
    CaptionBottom,
    LookAbove,
    LookBelow,
    LookLeft,
    LookRight,
    LookOther,
    LookPrevious,
    LookPrimary,
    AddArrow,
    CircleExisting
}

internal enum ClearScope
{
    All,
    CurrentScreen
}

internal sealed record CompanionCommand(CompanionCommandKind Kind, ClearScope Scope = ClearScope.All);

/// <summary>
/// 陪同类口语/文字指令：清除标注、字幕大小和位置、切换观察屏幕、给已有标注加箭头或圈。
/// 只匹配完整的短句，避免把普通任务误判成这些指令。文字和语音转写走同一入口。
/// </summary>
internal static class CompanionCommands
{
    private static readonly string[] Prefixes =
    [
        "麻烦你", "麻烦", "请你", "请", "你能不能", "能不能", "你可以", "可以", "你能", "能否", "帮我", "给我", "你"
    ];

    public static string Normalize(string text)
    {
        var t = AgentTaskPolicy.CleanSpeech(text.Trim());
        t = string.Concat(t.Where(c => !char.IsWhiteSpace(c)));
        t = t.Trim('。', '！', '!', '？', '?', '.', '，', ',', '～', '~');
        var changed = true;
        while (changed)
        {
            changed = false;
            foreach (var prefix in Prefixes)
            {
                if (t.Length > prefix.Length && t.StartsWith(prefix, StringComparison.Ordinal))
                {
                    t = t[prefix.Length..].TrimStart('，', ',');
                    changed = true;
                }
            }
        }
        return t;
    }

    public static CompanionCommand? Parse(string text)
    {
        if (string.IsNullOrWhiteSpace(text) || text.Length > 80) return null;
        var raw = string.Concat(text.Where(c => !char.IsWhiteSpace(c)));
        // 与 AgentTaskPolicy/ScriptUsePolicy 共用 TextIntent 的子句/否定规则（P1-B12），不再各自维护否定词。
        if (raw.TrimEnd('。', '！', '!').EndsWith('吗') || TextIntent.SplitClauses(text).Any(TextIntent.IsNegatedClause))
            return null;
        var t = Normalize(text);
        if (t.Length == 0) return null;

        if (IsClearAnnotations(t))
        {
            var currentOnly = (t.Contains("这块", StringComparison.Ordinal) || t.Contains("当前", StringComparison.Ordinal)
                || t.Contains("这个屏幕", StringComparison.Ordinal))
                && !(t.Contains("两块", StringComparison.Ordinal) || t.Contains("所有屏幕", StringComparison.Ordinal)
                || t.Contains("全部屏幕", StringComparison.Ordinal));
            return new(CompanionCommandKind.ClearAnnotations, currentOnly ? ClearScope.CurrentScreen : ClearScope.All);
        }

        if (t.Contains("字幕", StringComparison.Ordinal) || t.Contains("字号", StringComparison.Ordinal))
        {
            if ((t.Contains("跟随", StringComparison.Ordinal) || t.Contains("跟着", StringComparison.Ordinal))
                && (t.Contains("光标", StringComparison.Ordinal) || t.Contains("鼠标", StringComparison.Ordinal)))
                return new(CompanionCommandKind.CaptionFollowCursor);
            if (t.Contains("光标", StringComparison.Ordinal) && !t.Contains('大') && !t.Contains('小'))
                return new(CompanionCommandKind.CaptionFollowCursor);
            var bigger = t.Contains('大') || t.Contains("放大", StringComparison.Ordinal);
            var smaller = t.Contains('小') || t.Contains("缩小", StringComparison.Ordinal);
            if (bigger && !smaller) return new(CompanionCommandKind.CaptionLarger);
            if (smaller && !bigger) return new(CompanionCommandKind.CaptionSmaller);
            if (t.Contains("中间", StringComparison.Ordinal) || t.Contains("居中", StringComparison.Ordinal))
                return new(CompanionCommandKind.CaptionCenter);
            if (t.Contains("底部", StringComparison.Ordinal))
                return new(CompanionCommandKind.CaptionBottom);
            if ((t.Contains("顶部", StringComparison.Ordinal) || t.Contains("原来", StringComparison.Ordinal) || t.Contains("默认", StringComparison.Ordinal)
                 || t.Contains("浮条", StringComparison.Ordinal) || t.Contains("回去", StringComparison.Ordinal))
                && (t.Contains('回') || t.Contains('放') || t.Contains("恢复", StringComparison.Ordinal) || t.Contains("固定", StringComparison.Ordinal)))
                return new(CompanionCommandKind.CaptionBelowBar);
            return null;
        }

        if (t.Contains('屏'))
        {
            var look = t.Contains('看') || t.Contains('回') || t.Contains("切换", StringComparison.Ordinal) || t.Contains("切到", StringComparison.Ordinal)
                || t.Contains("观察", StringComparison.Ordinal);
            if (look)
            {
                if (t.Contains('回') && (t.Contains("刚刚", StringComparison.Ordinal) || t.Contains("刚才", StringComparison.Ordinal)
                    || t.Contains("原来", StringComparison.Ordinal) || t.Contains("上一", StringComparison.Ordinal) || t.Contains("之前", StringComparison.Ordinal)))
                    return new(CompanionCommandKind.LookPrevious);
                if (t.Contains("上面", StringComparison.Ordinal) || t.Contains("上边", StringComparison.Ordinal) || t.Contains("上方", StringComparison.Ordinal))
                    return new(CompanionCommandKind.LookAbove);
                if (t.Contains("下面", StringComparison.Ordinal) || t.Contains("下边", StringComparison.Ordinal) || t.Contains("下方", StringComparison.Ordinal))
                    return new(CompanionCommandKind.LookBelow);
                if (t.Contains("左边", StringComparison.Ordinal) || t.Contains("左侧", StringComparison.Ordinal))
                    return new(CompanionCommandKind.LookLeft);
                if (t.Contains("右边", StringComparison.Ordinal) || t.Contains("右侧", StringComparison.Ordinal))
                    return new(CompanionCommandKind.LookRight);
                if (t.Contains("另一", StringComparison.Ordinal) || t.Contains("另外", StringComparison.Ordinal))
                    return new(CompanionCommandKind.LookOther);
                if (t.Contains("主屏", StringComparison.Ordinal) || t.Contains("主显示", StringComparison.Ordinal))
                    return new(CompanionCommandKind.LookPrimary);
            }
        }

        if (t.Contains("箭头", StringComparison.Ordinal) && t.Length <= 14
            && (t.Contains('打') || t.Contains('加') || t.Contains('画') || t.Contains('来') || t.Contains('标')))
            return new(CompanionCommandKind.AddArrow);

        if (t.Length <= 14 && (t.Contains("圈出来", StringComparison.Ordinal) || t.Contains("圈一下", StringComparison.Ordinal)
            || t.Contains("画个圈", StringComparison.Ordinal) || t.Contains("画圈", StringComparison.Ordinal) || t.Contains("圈起来", StringComparison.Ordinal)))
            return new(CompanionCommandKind.CircleExisting);

        return null;
    }

    private static bool IsClearAnnotations(string t)
    {
        if (!t.Contains("标注", StringComparison.Ordinal)) return false;
        var verbs = new[] { "清除", "清空", "去掉", "删掉", "删除", "擦掉", "移除", "清理", "清掉", "取消" };
        if (!verbs.Any(v => t.Contains(v, StringComparison.Ordinal))) return false;
        // 去掉动词和常见修饰后，剩下的只能是与屏幕、标注相关的字，避免误伤“清除标注后打开记事本”。
        var rest = t;
        foreach (var word in verbs.Concat(["把", "将", "屏幕上的", "屏幕上", "屏幕", "所有的", "所有", "全部", "全都", "都", "的",
                     "标注", "两块", "当前", "这块", "这个", "一下", "掉", "了", "吧", "那些", "这些"]))
            rest = rest.Replace(word, "", StringComparison.Ordinal);
        return rest.Length == 0;
    }
}

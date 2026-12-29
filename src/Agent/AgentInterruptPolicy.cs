namespace OurSky.Agent;

/// <summary>
/// S2-B 打断细化：把「用户正在说话或输入」分成四类，各自走不同路径，不互相误伤。
/// - 打断播报（BargeIn）：只停止当前 TTS 播报/面板字幕，不动正在执行的任务；
/// - 改口（Revision）：走 S1-C，把文本并入运行中的工具循环，不取消任务；
/// - 停止（Stop）：走停止路径，取消任务/结束会话；
/// - 新任务（NewTask）：先取消当前任务，再按新指令开始。
/// 判定是纯函数、可测；与 <see cref="AgentRevisionPolicy"/> 保持一致（停止优先，改口次之）。
/// </summary>
internal enum InterruptKind
{
    None,
    BargeIn,
    Revision,
    Stop,
    NewTask
}

internal static class AgentInterruptPolicy
{
    /// <summary>纯打断语（不含新目标、不是改口/停止）：只停播报，不动任务。</summary>
    private static readonly string[] BargeInPhrases =
    [
        "等一下", "等一下下", "等等", "等一等", "先等等", "稍等", "先别说了", "别说了", "静音", "住口",
        "别念了", "先停一下", "停止播报", "暂停播放", "别播了", "别说话", "安静", "安静点", "闭嘴"
    ];

    private static readonly string[] PolitePrefixes =
    [
        "麻烦你", "麻烦", "请你", "请", "帮我", "赶紧", "立刻", "马上", "快", "先", "你"
    ];

    private static readonly char[] TrailingParticles = ['吧', '呀', '啊', '嘛', '哦', '了'];

    /// <summary>把一句用户文本分类。空/纯空白返回 None。</summary>
    public static InterruptKind Classify(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return InterruptKind.None;
        var trimmed = text.Trim();
        // 停止口令优先（与 SubmitTextAsync 的停止口令一致，并兼容 AgentRevisionPolicy.StopPhrases）。
        if (IsStop(text)) return InterruptKind.Stop;
        // 纯打断语：只停播报。
        if (IsBargeInOnly(trimmed)) return InterruptKind.BargeIn;
        // 改口：走 S1-C 并入循环。
        if (AgentRevisionPolicy.IsRevision(text)) return InterruptKind.Revision;
        return InterruptKind.NewTask;
    }

    public static bool IsStop(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return false;
        var trimmed = text.Trim().TrimEnd('。', '！', '!', '？', '?', '，', ',', ' ');
        if (AgentRevisionPolicy.IsStopPhrase(text) || AgentRevisionPolicy.IsStopPhrase(trimmed)) return true;
        // 「请停止吧」「快停下」：去掉请求前缀和句尾语气词后再精确匹配，不把「停止后打开 QQ」误判为停止。
        foreach (var candidate in Candidates(trimmed))
            if (AgentRevisionPolicy.IsStopPhrase(candidate)) return true;
        return false;
    }

    public static bool IsBargeInOnly(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return false;
        var trimmed = text.Trim().TrimEnd('。', '！', '!', '，', ',', '？', '?', ' ');
        foreach (var candidate in Candidates(trimmed))
            if (BargeInPhrases.Contains(candidate, StringComparer.Ordinal)) return true;
        return false;
    }

    /// <summary>原文、去句尾语气词、去句首请求词三种形态依次尝试；保留原句，不做模糊包含。</summary>
    private static IEnumerable<string> Candidates(string trimmed)
    {
        yield return trimmed;
        var noTail = trimmed.TrimEnd(TrailingParticles).Trim();
        if (noTail.Length > 0) yield return noTail;
        var core = StripPolite(noTail);
        if (core.Length > 0) yield return core;
        var coreNoTail = core.TrimEnd(TrailingParticles).Trim();
        if (coreNoTail.Length > 0) yield return coreNoTail;
    }

    private static string StripPolite(string text)
    {
        var changed = true;
        while (changed)
        {
            changed = false;
            foreach (var prefix in PolitePrefixes)
            {
                if (text.Length <= prefix.Length || !text.StartsWith(prefix, StringComparison.Ordinal)) continue;
                text = text[prefix.Length..].TrimStart('，', ',', ' ');
                changed = true;
            }
        }
        return text;
    }
}

using OurSky.Agent;
using OurSky.Speech;

namespace OurSky.Desktop;

/// <summary>语音/文字指令的意图。优先级：Stop &gt; BargeInOnly &gt; Companion &gt; Revision &gt; Question &gt; Unclear &gt; NewTask &gt; Ambiguous。</summary>
internal enum VoiceIntentKind
{
    Unclear,
    Stop,
    BargeInOnly,
    Companion,
    Revision,
    Question,
    /// <summary>识别到了文字，但既不是已知控制语，也没有可执行的动作信号（疑似误识别/半句话）；不冒然取消当前任务。</summary>
    Ambiguous,
    NewTask
}

/// <summary>「这句话该对运行中的任务做什么」的策略结果（纯函数）。</summary>
internal enum VoiceTaskAction
{
    /// <summary>停止：取消当前任务（无任务时等同停止会话）。</summary>
    CancelTask,
    /// <summary>仅停播报，任务继续。</summary>
    StopPlayback,
    /// <summary>改口并入运行中的工具循环。</summary>
    Steer,
    /// <summary>对运行中的任务提问：作为「提问」注入下一轮，任务继续。</summary>
    SteerQuestion,
    /// <summary>陪同指令（字幕/标注/切屏），不取消任务。</summary>
    Companion,
    /// <summary>没听清/噪声/听不懂：保留任务，恢复执行。</summary>
    KeepTask,
    /// <summary>没听清/噪声且没有任务：忽略。</summary>
    Ignore,
    /// <summary>新任务：沿用现有逻辑（取消当前任务后按新指令执行）。</summary>
    NewTask
}

/// <summary>一次意图判定的完整结果：种类 + 置信度 + 规范化文本 + 判定依据（供字幕/诊断）。</summary>
internal sealed record VoiceIntentDecision(VoiceIntentKind Kind, double Confidence, string Text, string Reason);

/// <summary>
/// 边听边做：把一句话分类为意图（纯词表规则、无网络、零 token），供 MainWindow 的语音分支使用。
/// 第 43 轮增强：
/// - 先经过 <see cref="TranscriptNormalizer"/> 做同音纠错与去语气词，再判定（「打开威信」→「打开微信」）；
/// - 区分「请求」与「疑问」：「能不能帮我打开微信？」是请求，不是 Question；
/// - 新增 Ambiguous：识别到字但没有动作信号时不取消正在执行的任务；
/// - 停止/打断支持「请停止吧」「先等一下」等礼貌式变体（由 <see cref="AgentInterruptPolicy"/> 统一判定）。
/// </summary>
internal static class VoiceIntentRouter
{
    private static readonly string[] PolitePrefixes =
    [
        "麻烦帮我", "麻烦你", "麻烦", "请你", "请帮我", "请", "帮我", "给我", "替我", "能不能", "可不可以",
        "能否", "你能", "你可以", "可以", "我要你", "我想", "我要", "你"
    ];

    private static readonly string[] QuestionPhrases =
    [
        "为什么", "为啥", "怎么", "什么", "哪里", "哪个", "哪些", "哪一", "多少", "几点", "多久",
        "是不是", "能不能", "可不可以", "有没有", "会不会", "对不对", "好不好"
    ];

    private static readonly string[] RequestMarkers =
    [
        "帮我", "帮忙", "请", "麻烦", "给我", "替我", "能不能", "可不可以", "可以", "能否", "能帮"
    ];

    private static readonly string[] AckPhrases =
    [
        "好", "好的", "好嘞", "行", "可以", "对", "是", "谢谢", "多谢", "知道了", "明白", "明白吗",
        "嗯好", "收到", "没问题", "ok"
    ];

    private static readonly string[] SocialPhrases =
    [
        "你好", "您好", "在吗", "嗨", "喂", "测试", "测试一下", "能听到吗", "听得到吗", "听得到", "hello", "hi"
    ];

    /// <summary>出现这些词才认为是一句「要做点什么」的话；否则视为半句/误识别（Ambiguous）。</summary>
    private static readonly string[] CommandSignals =
    [
        "打开", "启动", "关闭", "退出", "切换", "点击", "双击", "输入", "键入", "按下", "拖动", "滚动",
        "最大", "最小", "还原", "截图", "画", "搜索", "查找", "发送", "删除", "保存", "复制", "粘贴",
        "运行", "执行", "设置", "调整", "调到", "调高", "调低", "调大", "调小", "播放", "暂停", "停止",
        "取消", "清除", "标注", "字幕", "屏幕", "音量", "亮度", "锁屏", "休眠", "重启", "刷新", "新建",
        "创建", "重命名", "移动", "剪切", "上传", "下载", "安装", "卸载", "登录", "帮我", "请", "麻烦",
        "把", "将", "给我"
    ];

    private static readonly char[] TrailingParticles = ['吧', '呀', '啊', '嘛', '哦', '呗'];

    public static VoiceIntentKind Classify(string? text) => ClassifyDecision(text).Kind;

    /// <summary>是否是一个「立即可执行」的短命令（停止/只打断）。用于准流式 Partial 提前响应。</summary>
    public static bool TryClassifyQuick(string? text, out VoiceIntentKind kind)
    {
        var decision = ClassifyDecision(text);
        kind = decision.Kind;
        return kind is VoiceIntentKind.Stop or VoiceIntentKind.BargeInOnly && decision.Confidence >= 0.9;
    }

    public static VoiceIntentDecision ClassifyDecision(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return new(VoiceIntentKind.Unclear, 0, "", "空输入");
        var normalized = TranscriptNormalizer.Normalize(text).Text.Trim();
        if (normalized.Length == 0) return new(VoiceIntentKind.Unclear, 0, "", "空输入");
        var letters = new string(normalized.Where(char.IsLetterOrDigit).ToArray());
        if (letters.Length == 0) return new(VoiceIntentKind.Unclear, 0, normalized, "仅标点");

        var matching = MatchingForm(normalized);
        if (matching.Length == 0) return new(VoiceIntentKind.Unclear, 0, normalized, "仅语气词");

        if (AgentInterruptPolicy.IsStop(matching))
            return new(VoiceIntentKind.Stop, 0.98, normalized, "停止口令");
        if (AgentInterruptPolicy.IsBargeInOnly(matching))
            return new(VoiceIntentKind.BargeInOnly, 0.95, normalized, "纯打断语");
        if (CompanionCommands.Parse(normalized) is not null)
            return new(VoiceIntentKind.Companion, 0.9, normalized, "陪同指令");
        if (AgentRevisionPolicy.IsRevision(matching))
            return new(VoiceIntentKind.Revision, 0.85, normalized, "改口标记");

        if (IsQuestion(normalized, matching))
            return new(VoiceIntentKind.Question, 0.8, normalized, "疑问句");

        var bare = StripParticles(matching).ToLowerInvariant();
        if (letters.Length <= 1 || AckPhrases.Contains(bare, StringComparer.Ordinal)
            || SocialPhrases.Contains(bare, StringComparer.Ordinal) || TranscriptNormalizer.IsOnlyFiller(normalized))
            return new(VoiceIntentKind.Unclear, 0.9, normalized, "语气词/应答/寒暄");

        if (HasCommandSignal(matching))
            return new(VoiceIntentKind.NewTask, 0.8, normalized, "含动作信号");

        return new(VoiceIntentKind.Ambiguous, 0.35, normalized, "无动作信号");
    }

    private static bool IsQuestion(string normalized, string matching)
    {
        var trimmed = normalized.Trim();
        var core = matching.Trim();
        // 「为什么/怎么/如何」起头基本都是在问，而不是下令（「怎么打开记事本」是提问）。
        if (core.StartsWith("怎么", StringComparison.Ordinal) || core.StartsWith("为什么", StringComparison.Ordinal)
            || core.StartsWith("为啥", StringComparison.Ordinal) || core.StartsWith("如何", StringComparison.Ordinal)
            || core.StartsWith("咋", StringComparison.Ordinal))
            return true;
        // 有请求词 + 动作信号 = 请求而不是疑问（「能不能帮我打开微信？」）。
        if (HasRequestMarker(trimmed) && HasCommandSignal(matching)) return false;
        if (trimmed.EndsWith('?') || trimmed.EndsWith('？') || normalized.EndsWith('吗') || normalized.EndsWith('呢'))
            return true;
        return QuestionPhrases.Any(p => core.Contains(p, StringComparison.Ordinal)) && !HasCommandSignal(core);
    }

    private static bool HasRequestMarker(string text)
        => RequestMarkers.Any(marker => text.Contains(marker, StringComparison.Ordinal));

    private static bool HasCommandSignal(string text)
        => CommandSignals.Any(signal => text.Contains(signal, StringComparison.Ordinal));

    /// <summary>去掉礼貌前缀与句尾语气词后的核心文本（只用于匹配，不用于执行文本）。</summary>
    private static string MatchingForm(string normalized)
    {
        var t = normalized.Trim().Trim('。', '！', '!', '？', '?', '，', ',', '、', ' ');
        for (var guard = 0; guard < 4; guard++)
        {
            var changed = false;
            foreach (var prefix in PolitePrefixes)
            {
                if (t.Length <= prefix.Length || !t.StartsWith(prefix, StringComparison.Ordinal)) continue;
                t = t[prefix.Length..].TrimStart('，', ',', ' ', '、');
                changed = true;
                break;
            }
            if (!changed) break;
        }
        return t.TrimEnd(TrailingParticles).Trim();
    }

    private static string StripParticles(string text)
        => text.Trim().TrimEnd('。', '！', '!', '？', '?', '，', ',', '、', ' ').TrimEnd(TrailingParticles).Trim();
}

/// <summary>
/// 把意图 + 是否正在执行映射为动作。第 43 轮修正：
/// - Question 在任务运行中不再走 NewTask（此前会取消任务），改为作为提问并入下一轮（SteerQuestion）；
/// - Ambiguous 在任务运行中 KeepTask（不因半句话/误识别取消任务），空闲时按 NewTask 交给上层处理。
/// </summary>
internal static class VoiceTaskPolicy
{
    public static VoiceTaskAction Decide(VoiceIntentKind kind, bool taskRunning) => kind switch
    {
        VoiceIntentKind.Stop => VoiceTaskAction.CancelTask,
        VoiceIntentKind.BargeInOnly => VoiceTaskAction.StopPlayback,
        VoiceIntentKind.Companion => VoiceTaskAction.Companion,
        VoiceIntentKind.Revision => taskRunning ? VoiceTaskAction.Steer : VoiceTaskAction.NewTask,
        VoiceIntentKind.Question => taskRunning ? VoiceTaskAction.SteerQuestion : VoiceTaskAction.NewTask,
        VoiceIntentKind.Unclear => taskRunning ? VoiceTaskAction.KeepTask : VoiceTaskAction.Ignore,
        VoiceIntentKind.Ambiguous => taskRunning ? VoiceTaskAction.KeepTask : VoiceTaskAction.NewTask,
        _ => VoiceTaskAction.NewTask
    };
}

using System.Text.RegularExpressions;

namespace OurSky.Speech;

/// <summary>一次转写纠错结果；Applied 记录命中的规则，便于测试与诊断（不落盘）。</summary>
internal sealed record TranscriptCorrection(string Text, IReadOnlyList<string> Applied)
{
    public bool Changed => Applied.Count > 0;
}

/// <summary>
/// 语音转写后处理（第 43 轮）：用「领域词表 + 常见同音误识别」把 ASR 的口语文本修正为可执行命令。
/// 原则：
/// - 只做保守替换：变体都是本场景下几乎不会作为正常词出现的错写，命中的规则全部记录；
/// - 去掉句首语气词/口头禅（嗯、啊、那个、然后…），解决「嗯打开记事本」被整句当噪声的问题；
/// - 幂等：同一文本重复调用结果不变；
/// - 不猜、不扩写：未知文本原样返回，由意图路由判为 Ambiguous，而不是硬改成语义。
/// 词表同时作为云端 ASR 的 hotword prompt 来源（一份来源，两处受益）。
/// </summary>
internal static partial class TranscriptNormalizer
{
    private static readonly (string Canonical, string[] Variants)[] Lexicon =
    [
        ("微信", ["威信", "维信", "微心", "为信"]),
        ("记事本", ["记事薄", "记视本", "济事本", "记事版"]),
        ("浏览器", ["浏览起", "流览器", "刘览器", "浏览奇"]),
        ("计算器", ["计算起", "记算器", "计祘器"]),
        ("资源管理器", ["资源管理起"]),
        ("任务管理器", ["任务管理起"]),
        ("最大化", ["最大话", "最大划", "最大画"]),
        ("最小化", ["最小话", "最小划", "最小画"]),
        ("窗口", ["窗扣", "窗品"]),
        ("屏幕", ["屏目", "平幕"]),
        ("截图", ["结图", "截途"]),
        ("画图", ["化图"]),
        ("播放", ["播发", "波放"]),
        ("暂停", ["暂听", "赞停"]),
        ("取消", ["取笑", "取销"]),
        ("关闭", ["官闭"]),
        ("打开", ["打凯", "大凯"]),
        ("切换", ["切还", "且换"]),
        ("搜索", ["收索", "搜所"]),
        ("输入", ["书入", "输如"]),
        ("点击", ["点几"]),
        ("发送", ["发宋", "发松"]),
        ("删除", ["删出", "山除"]),
        ("保存", ["保村", "报存"]),
        ("文件夹", ["文件家"]),
        ("桌面", ["卓面", "桌棉"]),
        ("任务栏", ["任务兰"]),
        ("开始菜单", ["开始菜但"]),
        ("钉钉", ["丁丁", "叮叮"]),
        ("飞书", ["非书", "飞输"]),
        ("腾讯会议", ["腾讯会意"]),
        ("网易云音乐", ["网易云英乐"]),
        ("播放器", ["播发器", "波放器"]),
        ("音乐", ["英乐", "音月"]),
        ("音量", ["音亮"]),
        ("亮度", ["亮渡"]),
        ("设置", ["设制", "社置"]),
        ("控制面板", ["控制面版"]),
        ("回收站", ["回收赞"])
    ];

    /// <summary>整句误听（来自真实 TTS 复测与常见连读），优先于单词替换。</summary>
    private static readonly (string From, string To)[] PhraseFixes =
    [
        ("最大贯穿口", "最大化窗口"),
        ("打开的清单", "打开记事本"),
        ("当我打开听罢由", "帮我打开QQ"),
        ("打开听罢由", "打开QQ"),
        ("听罢由", "QQ"),
        ("当我打开的信贷", "帮我打开记事本"),
        ("当我打开", "帮我打开"),
        ("把字幕条大", "把字幕调大"),
        ("今后享有现在", "屏幕上有什么"),
        ("在近代修筑你好", "在记事本输入你好"),
        ("听切", "停止"),
        ("当以下", "等一下")
    ];

    /// <summary>命令线索词：本地 SAPI 置信度普遍偏低，只有规范化后确实像桌面指令时才允许按命令下限放行。</summary>
    private static readonly string[] CommandCues =
    [
        "打开", "关闭", "最大化", "最小化", "停止", "取消", "暂停", "继续", "等一下",
        "截图", "截屏", "清除", "删除", "保存", "发送", "输入", "搜索", "播放", "开始",
        "调大", "调小", "字幕", "屏幕", "音量", "亮度", "看屏"
    ];

    private static readonly string[] Fillers =
    [
        "嗯", "啊", "呃", "额", "哦", "噢", "唉", "哎", "诶", "喂",
        "那个", "这个", "然后", "就是", "那么", "好吧"
    ];

    /// <summary>云端 ASR 热词（不含变体，只放正确词，避免把错词也带偏）。</summary>
    public static IReadOnlyList<string> Hotwords { get; } =
        ["打开", "关闭", "最大化", "最小化", "窗口", "屏幕", "截图", "画图", "记事本", "计算器",
         "浏览器", "资源管理器", "任务管理器", "微信", "钉钉", "飞书", "腾讯会议", "设置", "音量",
         "亮度", "关闭麦克风", "停止", "取消", "清除标注", "字幕", "切换到QQ"];

    public static string DefaultAsrPrompt => "桌面助手中文命令词：" + string.Join("、", Hotwords) + "。";

    [GeneratedRegex(@"^(?:(?:嗯+|啊+|呃+|额+|哦+|噢+|唉+|哎+|诶+|喂+|那个|这个|就是|然后|那么|好吧)[，,、。.\s]*)+")]
    private static partial Regex LeadingFiller();

    [GeneratedRegex(@"[ \t\u3000]+")]
    private static partial Regex Spaces();

    /// <summary>规范化转写文本：整句修正 → 同音词修正 → 去句首语气词 → 压缩空白。幂等。</summary>
    public static TranscriptCorrection Normalize(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return new TranscriptCorrection("", Array.Empty<string>());
        var current = Spaces().Replace(text.Trim(), " ");
        var applied = new List<string>();
        foreach (var (from, to) in PhraseFixes)
        {
            if (!current.Contains(from, StringComparison.Ordinal)) continue;
            current = current.Replace(from, to, StringComparison.Ordinal);
            applied.Add($"{from}→{to}");
        }
        foreach (var (canonical, variants) in Lexicon)
        {
            foreach (var variant in variants)
            {
                if (!current.Contains(variant, StringComparison.Ordinal)) continue;
                current = current.Replace(variant, canonical, StringComparison.Ordinal);
                applied.Add($"{variant}→{canonical}");
            }
        }
        var stripped = LeadingFiller().Replace(current, "");
        if (stripped.Length > 0 && !string.Equals(stripped, current, StringComparison.Ordinal))
        {
            applied.Add("去句首语气词");
            current = stripped.Trim();
        }
        return new TranscriptCorrection(current.Trim(), applied);
    }

    /// <summary>该文本是否只是语气词/口头禅（不是命令）。</summary>
    public static bool IsOnlyFiller(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return true;
        var letters = new string(text.Where(char.IsLetterOrDigit).ToArray());
        if (letters.Length == 0) return true;
        var stripped = LeadingFiller().Replace(letters, "");
        return stripped.Length == 0 || Fillers.Contains(letters, StringComparer.Ordinal);
    }

    /// <summary>规范化文本是否为保守可接受的桌面命令（供本地识别低置信度命令放行；不是完整意图判定）。</summary>
    public static bool LooksLikeCommand(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return false;
        var normalized = Normalize(text).Text;
        if (normalized.Length is < 2 or > 40 || IsOnlyFiller(normalized)) return false;
        if (Hotwords.Any(h => normalized.Contains(h, StringComparison.OrdinalIgnoreCase))) return true;
        return CommandCues.Any(cue => normalized.Contains(cue, StringComparison.Ordinal));
    }
}

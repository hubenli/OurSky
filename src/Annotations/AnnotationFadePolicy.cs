namespace OurSky.Annotations;

/// <summary>
/// U-1 标注淡出策略（默认关闭）：
/// 环境变量 <c>OURSKY_ANNOTATION_FADE_MS</c> 设置「显示多久后开始淡出」（毫秒，≥100 才生效，上限 60000）。
/// 未设置或非法值 = 0 = 不淡出（保持原行为）。淡出前须真机验证，默认不开。
/// </summary>
internal static class AnnotationFadePolicy
{
    public const string Env = "OURSKY_ANNOTATION_FADE_MS";
    public const int MinFadeMs = 100;
    public const int MaxFadeMs = 60000;

    public static int FadeMs => Parse(Environment.GetEnvironmentVariable(Env));

    public static int Parse(string? raw)
    {
        if (!int.TryParse(raw?.Trim(), out var value)) return 0;
        if (value < MinFadeMs) return 0;
        return Math.Min(value, MaxFadeMs);
    }

    public static bool Enabled => FadeMs > 0;
}

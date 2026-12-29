namespace OurSky.Automation.Execution;

/// <summary>鼠标速度档位（对照 Skydive 官方「可自定义鼠标速度」）。</summary>
internal enum MouseSpeed
{
    Slow,
    Normal,
    Fast
}

/// <summary>
/// 鼠标注入节奏档位（环境变量 <c>OURSKY_MOUSE_SPEED=slow|normal|fast</c>）。
/// 默认 Normal = 现有延时（行为不变）；Slow 把注入间的停顿 ×1.6（更便于追踪光标），Fast 减半。
/// 只缩放延时，不改变点击语义与动作顺序。
/// </summary>
internal static class MouseSpeedPolicy
{
    public const string Env = "OURSKY_MOUSE_SPEED";

    public static MouseSpeed Speed => Parse(Environment.GetEnvironmentVariable(Env));

    public static MouseSpeed Parse(string? raw) => raw?.Trim().ToLowerInvariant() switch
    {
        "slow" => MouseSpeed.Slow,
        "fast" => MouseSpeed.Fast,
        _ => MouseSpeed.Normal
    };

    public static int Scale(int baselineMs, MouseSpeed speed) => speed switch
    {
        MouseSpeed.Slow => (int)Math.Ceiling(baselineMs * 1.6),
        MouseSpeed.Fast => Math.Max(1, baselineMs / 2),
        _ => baselineMs
    };

    /// <summary>按当前环境变量档位缩放延时（毫秒）。</summary>
    public static int Scale(int baselineMs) => Scale(baselineMs, Speed);
}

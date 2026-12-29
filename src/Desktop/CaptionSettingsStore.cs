using System.IO;
using System.Text.Json;

namespace OurSky.Desktop;

/// <summary>
/// 视觉细节（docs/18）：字幕字号/位置记忆。只持久化 UI 配置（纯配置，不含对话/媒体/截图/音频）。
/// 默认路径 %LOCALAPPDATA%\OurSky\ui-settings.json；环境变量 OURSKY_UI_SETTINGS_PATH 可覆盖（测试/便携）。
/// 文件缺失、损坏或取值非法时一律回退默认（字号 15、浮条下方）。
/// </summary>
internal static class CaptionSettingsStore
{
    public const string PathEnv = "OURSKY_UI_SETTINGS_PATH";

    private static readonly JsonSerializerOptions Options = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true,
        WriteIndented = true
    };

    private sealed record CaptionState(int FontIndex, string Placement);

    public static string DefaultPath => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "OurSky", "ui-settings.json");

    public static string ResolvePath()
        => Environment.GetEnvironmentVariable(PathEnv) is { Length: > 0 } configured ? configured : DefaultPath;

    public static CaptionSettings Load(string? path = null) => LoadFrom(path ?? ResolvePath());

    public static CaptionSettings LoadFrom(string path)
    {
        try
        {
            if (!File.Exists(path)) return new CaptionSettings();
            var json = File.ReadAllText(path);
            var state = JsonSerializer.Deserialize<CaptionState>(json, Options);
            if (state is null) return new CaptionSettings();
            var placement = Enum.TryParse<CaptionPlacement>(state.Placement, ignoreCase: true, out var parsed)
                            && Enum.IsDefined(typeof(CaptionPlacement), parsed)
                ? parsed
                : CaptionPlacement.BelowBar;
            return new CaptionSettings(state.FontIndex, placement);
        }
        catch (Exception) { return new CaptionSettings(); }
    }

    public static void Save(CaptionSettings settings, string? path = null) => SaveTo(settings, path ?? ResolvePath());

    public static void SaveTo(CaptionSettings settings, string path)
    {
        try
        {
            var dir = Path.GetDirectoryName(path);
            if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
            File.WriteAllText(path, JsonSerializer.Serialize(new CaptionState(settings.FontIndex, settings.Placement.ToString()), Options));
        }
        catch (Exception) { /* 配置写失败不影响字幕功能 */ }
    }
}

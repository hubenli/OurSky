using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;

namespace OurSky.Capture;

/// <summary>逐应用隐私级别：允许 / 仅观察（只看不能动）/ 排除（不进采集与模型输入）。</summary>
public enum AppPrivacyMode
{
    Allow = 0,
    ObserveOnly = 1,
    Exclude = 2
}

/// <summary>
/// S3-B 逐应用隐私规则（对标 Freefall/Open Skydive 的逐应用隐私）：环境变量
/// OURSKEY_AGENT_PRIVACY 写成「应用=级别」列表，分号或逗号分隔，级别 allow|observe|exclude（支持中文别名）。
/// 键可以是进程名、带 .exe 的文件名或完整路径；匹配时取文件名去扩展名并转小写。
/// 默认空＝全部 Allow，不改变既有行为。规则只影响采集/输入门禁，不参与模型提示。
/// </summary>
public sealed class AgentPrivacyPolicy
{
    public const string Env = "OURSKY_AGENT_PRIVACY";

    private readonly IReadOnlyDictionary<string, AppPrivacyMode> _rules;

    public AgentPrivacyPolicy(IReadOnlyDictionary<string, AppPrivacyMode>? rules = null)
        => _rules = rules ?? new Dictionary<string, AppPrivacyMode>(StringComparer.OrdinalIgnoreCase);

    public static AgentPrivacyPolicy Default { get; } = new();

    private static readonly Lazy<AgentPrivacyPolicy> LazyCurrent = new(FromEnvironment);
    private static AgentPrivacyPolicy? _override;

    /// <summary>
    /// 运行期统一隐私策略入口（进程启动时读一次环境变量）。
    /// **三处消费方（WGC 抓帧遮罩 / ListWindows 过滤 / TargetAsync 输入拒绝）必须都读这里**，
    /// 否则会出现「画面已涂黑但还能点击」或「画面未涂黑但输入被拒」的不一致。
    /// 测试可通过 <see cref="OverrideForTests"/> 固定同一实例做断言。
    /// </summary>
    public static AgentPrivacyPolicy Active => _override ?? LazyCurrent.Value;

    /// <summary>历史名称，等价于 <see cref="Active"/>（保留兼容）。</summary>
    public static AgentPrivacyPolicy Current => Active;

    /// <summary>测试用：固定/还原运行期策略（传 null 清除覆盖）。</summary>
    internal static void OverrideForTests(AgentPrivacyPolicy? policy) => _override = policy;

    public int RuleCount => _rules.Count;
    public bool HasExclusions => _rules.Values.Any(m => m == AppPrivacyMode.Exclude);

    public static AgentPrivacyPolicy FromEnvironment()
        => Parse(Environment.GetEnvironmentVariable(Env));

    public static AgentPrivacyPolicy Parse(string? text)
    {
        var rules = new Dictionary<string, AppPrivacyMode>(StringComparer.OrdinalIgnoreCase);
        if (string.IsNullOrWhiteSpace(text)) return new AgentPrivacyPolicy(rules);
        foreach (var token in text.Split([';', '；', ',', '，'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            // 分隔符优先找 '=' 或全角冒号；半角 ':' 用最后一个（路径里盘符的 ':' 在位置 1 不算）。
            var index = token.IndexOfAny(['=', '：']);
            if (index <= 0)
            {
                var colon = token.LastIndexOf(':');
                if (colon > 1) index = colon;
            }
            if (index <= 0) continue;
            var name = NormalizeName(token[..index]);
            if (name.Length == 0) continue;
            var mode = ParseMode(token[(index + 1)..]);
            rules[name] = mode;
        }
        return new AgentPrivacyPolicy(rules);
    }

    public static AppPrivacyMode ParseMode(string? text)
    {
        var key = (text ?? "").Trim().ToLowerInvariant();
        return key switch
        {
            "exclude" or "excluded" or "deny" or "block" or "排除" or "禁止" => AppPrivacyMode.Exclude,
            "observe" or "observeonly" or "observe-only" or "watch" or "仅观察" or "只读" => AppPrivacyMode.ObserveOnly,
            _ => AppPrivacyMode.Allow
        };
    }

    public static string NormalizeName(string? appOrPath)
    {
        if (string.IsNullOrWhiteSpace(appOrPath)) return "";
        var value = appOrPath.Trim().Trim('"');
        try { value = Path.GetFileName(value); } catch { }
        if (value.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)) value = value[..^4];
        return value.ToLowerInvariant();
    }

    public AppPrivacyMode ModeFor(string? appOrPath)
    {
        var name = NormalizeName(appOrPath);
        return name.Length > 0 && _rules.TryGetValue(name, out var mode) ? mode : AppPrivacyMode.Allow;
    }

    public bool IsExcluded(string? appOrPath) => ModeFor(appOrPath) == AppPrivacyMode.Exclude;
    public bool IsObserveOnly(string? appOrPath) => ModeFor(appOrPath) == AppPrivacyMode.ObserveOnly;

    /// <summary>是否允许对指定应用派发输入（点击/输入/快捷键/拖动/滚动）。排除与仅观察都不允许。</summary>
    public bool AllowsInput(string? appOrPath) => ModeFor(appOrPath) == AppPrivacyMode.Allow;

    /// <summary>是否允许出现在采集源列表与模型输入里。仅观察允许，排除不允许。</summary>
    public bool AllowsObservation(string? appOrPath) => ModeFor(appOrPath) != AppPrivacyMode.Exclude;
}

/// <summary>把屏幕矩形区域在 BGRA 帧里涂黑（隐私遮罩）；纯函数，便于测试。</summary>
public static class WindowMasker
{
    /// <summary>用 BGRA 画面坐标涂黑矩形，返回涂黑的像素数。矩形会被裁剪到帧边界。</summary>
    public static int Apply(Span<byte> bgra, int width, int height, IReadOnlyList<ChangedRegion> regions)
    {
        if (width <= 0 || height <= 0 || bgra.Length < width * height * 4) return 0;
        var painted = 0;
        foreach (var region in regions)
        {
            var left = Math.Max(0, region.X);
            var top = Math.Max(0, region.Y);
            var right = Math.Min(width, region.X + region.Width);
            var bottom = Math.Min(height, region.Y + region.Height);
            if (right <= left || bottom <= top) continue;
            for (var y = top; y < bottom; y++)
            {
                var row = y * width * 4;
                bgra.Slice(row + left * 4, (right - left) * 4).Clear();
                painted += (right - left);
            }
        }
        return painted;
    }

    /// <summary>把桌面物理坐标矩形换算到画面像素矩形（基于采集时的 CoordinateTransform）。</summary>
    public static ChangedRegion ToImageRegion(int left, int top, int right, int bottom, CoordinateTransform transform)
    {
        var x1 = (int)Math.Floor((left - transform.DesktopOriginX - transform.CropOriginX) * transform.ScaleX);
        var y1 = (int)Math.Floor((top - transform.DesktopOriginY - transform.CropOriginY) * transform.ScaleY);
        var x2 = (int)Math.Ceiling((right - transform.DesktopOriginX - transform.CropOriginX) * transform.ScaleX);
        var y2 = (int)Math.Ceiling((bottom - transform.DesktopOriginY - transform.CropOriginY) * transform.ScaleY);
        return new ChangedRegion(x1, y1, Math.Max(0, x2 - x1), Math.Max(0, y2 - y1));
    }
}

/// <summary>枚举被隐私规则排除的可见顶层窗口，并给出它们在桌面物理坐标下的矩形。</summary>
public static class PrivacyWindowScanner
{
    private struct RECT { public int Left, Top, Right, Bottom; }

    public static IReadOnlyList<ChangedRegion> ExcludedRects(AgentPrivacyPolicy policy)
    {
        if (policy is null || !policy.HasExclusions) return Array.Empty<ChangedRegion>();
        var list = new List<ChangedRegion>();
        EnumWindows((hwnd, _) =>
        {
            if (!IsWindowVisible(hwnd) || IsIconic(hwnd)) return true;
            if (!TryProcessName(hwnd, out var processName)) return true;
            if (!policy.IsExcluded(processName)) return true;
            if (!GetWindowRect(hwnd, out var rect)) return true;
            if (rect.Right > rect.Left && rect.Bottom > rect.Top)
                list.Add(new ChangedRegion(rect.Left, rect.Top, rect.Right - rect.Left, rect.Bottom - rect.Top));
            return true;
        }, IntPtr.Zero);
        return list;
    }

    public static bool TryProcessName(IntPtr hwnd, out string processName)
    {
        processName = "";
        GetWindowThreadProcessId(hwnd, out var pid);
        if (pid == 0) return false;
        try
        {
            using var process = Process.GetProcessById((int)pid);
            processName = process.ProcessName;
            return processName.Length > 0;
        }
        catch (ArgumentException) { return false; }
        catch (InvalidOperationException) { return false; }
    }

    [DllImport("user32.dll")] private static extern bool EnumWindows(EnumWindowsProc callback, IntPtr lParam);
    private delegate bool EnumWindowsProc(IntPtr hwnd, IntPtr lParam);
    [DllImport("user32.dll")] private static extern bool IsWindowVisible(IntPtr hwnd);
    [DllImport("user32.dll")] private static extern bool IsIconic(IntPtr hwnd);
    [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(IntPtr hwnd, out uint pid);
    [DllImport("user32.dll")] private static extern bool GetWindowRect(IntPtr hwnd, out RECT rect);
}

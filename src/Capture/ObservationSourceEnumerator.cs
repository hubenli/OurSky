using System.Runtime.InteropServices;
using System.Text;
using OurSky.Sessions;

namespace OurSky.Capture;

/// <summary>枚举可观察的显示器与顶层窗口（C2.1）。</summary>
public static class ObservationSourceEnumerator
{
    public static IReadOnlyList<ObservationSource> ListDisplays()
    {
        var list = new List<ObservationSource>();
        var index = 0;
        EnumDisplayMonitors(IntPtr.Zero, IntPtr.Zero, (hMon, _, _, _) =>
        {
            var info = new MONITORINFO { cbSize = Marshal.SizeOf<MONITORINFO>() };
            var name = "Display " + index;
            if (GetMonitorInfo(hMon, ref info))
            {
                var primary = (info.dwFlags & 1) != 0 ? " (主)" : string.Empty;
                name = $"显示器{index}{primary} {info.rcMonitor.Right - info.rcMonitor.Left}x{info.rcMonitor.Bottom - info.rcMonitor.Top} @({info.rcMonitor.Left},{info.rcMonitor.Top})";
            }

            list.Add(new ObservationSource(
                new SourceId($"display:{hMon.ToInt64():X}"),
                ObservationSourceKind.Display,
                name));
            index++;
            return true;
        }, IntPtr.Zero);
        return list;
    }

    public static IReadOnlyList<DisplayGeometry> ListDisplayGeometries()
    {
        var list = new List<DisplayGeometry>();
        var index = 0;
        var systemDpi = GetDpiForSystem();
        EnumDisplayMonitors(IntPtr.Zero, IntPtr.Zero, (hMon, _, _, _) =>
        {
            var info = new MONITORINFO { cbSize = Marshal.SizeOf<MONITORINFO>() };
            if (!GetMonitorInfo(hMon, ref info))
            {
                return true;
            }

            var primary = (info.dwFlags & 1) != 0;
            var w = info.rcMonitor.Right - info.rcMonitor.Left;
            var h = info.rcMonitor.Bottom - info.rcMonitor.Top;
            var dpi = systemDpi;
            try
            {
                // 若可用，按监视器中心点窗口 DPI 近似
                dpi = GetDpiForSystem();
            }
            catch
            {
                // keep system
            }

            var scale = dpi / 96.0;
            list.Add(new DisplayGeometry(
                new SourceId($"display:{hMon.ToInt64():X}"),
                $"显示器{index}{(primary ? " (主)" : string.Empty)}",
                info.rcMonitor.Left,
                info.rcMonitor.Top,
                w,
                h,
                primary,
                scale,
                scale));
            index++;
            return true;
        }, IntPtr.Zero);
        return list;
    }

    public static IReadOnlyList<ObservationSource> ListWindows(IntPtr? excludeHwnd = null)
    {
        var list = new List<ObservationSource>();
        EnumWindows((hwnd, _) =>
        {
            if (excludeHwnd is IntPtr ex && hwnd == ex)
            {
                return true;
            }

            if (!IsWindowVisible(hwnd) || IsIconic(hwnd))
            {
                return true;
            }

            var exStyle = GetWindowLong(hwnd, GwlExstyle);
            if ((exStyle & WsExToolwindow) != 0)
            {
                return true;
            }

            // 只要有所有者的弹出窗，跳过
            if (GetWindow(hwnd, GwOwner) != IntPtr.Zero)
            {
                return true;
            }

            var title = GetWindowTitle(hwnd);
            if (string.IsNullOrWhiteSpace(title))
            {
                return true;
            }

            // 跳过自身
            if (title.Contains("OurSky", StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }

            // S3-B 隐私：被排除应用不作为可观察窗口源出现。
            if (PrivacyWindowScanner.TryProcessName(hwnd, out var processName)
                && !AgentPrivacyPolicy.Active.AllowsObservation(processName))
            {
                return true;
            }

            list.Add(new ObservationSource(
                new SourceId($"hwnd:{hwnd.ToInt64():X}"),
                ObservationSourceKind.Window,
                Truncate(title, 80)));
            return true;
        }, IntPtr.Zero);

        return list
            .OrderBy(w => w.DisplayName, StringComparer.CurrentCultureIgnoreCase)
            .ToList();
    }

    public static IReadOnlyList<ObservationSource> ListAll(IntPtr? excludeHwnd = null)
    {
        var all = new List<ObservationSource>();
        all.AddRange(ListDisplays());
        all.AddRange(ListWindows(excludeHwnd));
        return all;
    }

    public static bool IsWindowMinimized(ObservationSource source)
    {
        var hwnd = TryResolveWindow(source);
        return hwnd != IntPtr.Zero && IsIconic(hwnd);
    }

    public static bool IsWindowAlive(ObservationSource source)
    {
        if (source.Kind == ObservationSourceKind.Display)
        {
            var hmon = TryResolveMonitor(source);
            return hmon != IntPtr.Zero;
        }

        var hwnd = TryResolveWindow(source);
        return hwnd != IntPtr.Zero && IsWindow(hwnd);
    }

    public static IntPtr TryResolveMonitor(ObservationSource source)
    {
        if (source.Kind != ObservationSourceKind.Display) return IntPtr.Zero;
        var id = source.Id.Value;
        if (id.StartsWith("display:", StringComparison.OrdinalIgnoreCase)
            && long.TryParse(id.AsSpan("display:".Length), System.Globalization.NumberStyles.HexNumber, null, out var handle))
        {
            return new IntPtr(handle);
        }

        return MonitorFromPoint(default, 1);
    }

    public static IntPtr TryResolveWindow(ObservationSource source)
    {
        if (source.Kind != ObservationSourceKind.Window) return IntPtr.Zero;
        var id = source.Id.Value;
        if (id.StartsWith("hwnd:", StringComparison.OrdinalIgnoreCase)
            && long.TryParse(id.AsSpan("hwnd:".Length), System.Globalization.NumberStyles.HexNumber, null, out var handle))
        {
            return new IntPtr(handle);
        }

        return IntPtr.Zero;
    }

    public static ObservationSource PrimaryDisplay()
    {
        var hmon = MonitorFromPoint(default, 1);
        var info = new MONITORINFO { cbSize = Marshal.SizeOf<MONITORINFO>() };
        var title = "主显示器";
        if (GetMonitorInfo(hmon, ref info))
        {
            title = $"主显示器 {info.rcMonitor.Right - info.rcMonitor.Left}x{info.rcMonitor.Bottom - info.rcMonitor.Top} @({info.rcMonitor.Left},{info.rcMonitor.Top})";
        }

        return new ObservationSource(new SourceId($"display:{hmon.ToInt64():X}"), ObservationSourceKind.Display, title);
    }

    private static string GetWindowTitle(IntPtr hwnd)
    {
        var len = GetWindowTextLength(hwnd);
        if (len <= 0) return string.Empty;
        var sb = new StringBuilder(len + 1);
        _ = GetWindowText(hwnd, sb, sb.Capacity);
        return sb.ToString();
    }

    private static string Truncate(string s, int max)
        => s.Length <= max ? s : s[..(max - 1)] + "…";

    private const int GwlExstyle = -20;
    private const int WsExToolwindow = 0x00000080;
    private const uint GwOwner = 4;

    private delegate bool MonitorEnumProc(IntPtr hMonitor, IntPtr hdcMonitor, IntPtr lprcMonitor, IntPtr dwData);
    private delegate bool EnumWindowsProc(IntPtr hWnd, IntPtr lParam);

    [DllImport("user32.dll")]
    private static extern bool EnumDisplayMonitors(IntPtr hdc, IntPtr lprcClip, MonitorEnumProc lpfnEnum, IntPtr dwData);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern bool GetMonitorInfo(IntPtr hMonitor, ref MONITORINFO lpmi);

    [DllImport("user32.dll")]
    private static extern IntPtr MonitorFromPoint(POINT pt, uint flags);

    [DllImport("user32.dll")]
    private static extern bool EnumWindows(EnumWindowsProc lpEnumFunc, IntPtr lParam);

    [DllImport("user32.dll")]
    private static extern bool IsWindowVisible(IntPtr hWnd);

    [DllImport("user32.dll")]
    private static extern bool IsIconic(IntPtr hWnd);

    [DllImport("user32.dll")]
    private static extern bool IsWindow(IntPtr hWnd);

    [DllImport("user32.dll")]
    private static extern int GetWindowLong(IntPtr hWnd, int nIndex);

    [DllImport("user32.dll")]
    private static extern IntPtr GetWindow(IntPtr hWnd, uint uCmd);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern int GetWindowText(IntPtr hWnd, StringBuilder lpString, int nMaxCount);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern int GetWindowTextLength(IntPtr hWnd);


    [DllImport("user32.dll")]
    private static extern uint GetDpiForSystem();

    [StructLayout(LayoutKind.Sequential)]
    private struct POINT { public int X; public int Y; }

    [StructLayout(LayoutKind.Sequential)]
    private struct RECT { public int Left, Top, Right, Bottom; }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct MONITORINFO
    {
        public int cbSize;
        public RECT rcMonitor;
        public RECT rcWork;
        public uint dwFlags;
    }
}

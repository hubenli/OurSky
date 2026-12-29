using System.Runtime.InteropServices;
using OurSky.Sessions;

namespace OurSky.Capture;

/// <summary>
/// GDI BitBlt 兜底抓屏（2026-12-28，用户反馈「几次提示无法捕捉画面」）：
/// 当 WGC 启动失败、不可用或超时无帧时，用桌面 DC 直接复制屏幕区域，保证 see_screen / 观察至少能拿到画面。
/// 仅作兜底：不含光标，跨 GPU/受保护内容可能为黑屏；隐私排除规则与 WGC 路径同源。
/// </summary>
internal static class GdiScreenCapture
{
    private static long _frameId;
    private const uint SrcCopy = 0x00CC0020;
    private const uint CaptureBlt = 0x40000000;

    public static CaptureFrame? Capture(ObservationSource source, string sourceVersion, out string error)
    {
        error = "";
        RECT rect;
        double originX, originY, dpiX, dpiY;
        if (source.Kind == ObservationSourceKind.Display)
        {
            var hmon = ObservationSourceEnumerator.TryResolveMonitor(source);
            if (hmon == IntPtr.Zero) hmon = MonitorFromPoint(default, 1);
            var info = new MONITORINFO { cbSize = Marshal.SizeOf<MONITORINFO>() };
            if (!GetMonitorInfo(hmon, ref info)) { error = "monitor_unavailable"; return null; }
            rect = info.rcMonitor;
            originX = rect.Left;
            originY = rect.Top;
            var dpi = GetDpiForSystem();
            dpiX = dpiY = dpi == 0 ? 1 : dpi / 96.0;
        }
        else
        {
            var hwnd = ObservationSourceEnumerator.TryResolveWindow(source);
            if (hwnd == IntPtr.Zero || !GetWindowRect(hwnd, out rect)) { error = "window_unavailable"; return null; }
            originX = rect.Left;
            originY = rect.Top;
            var dpi = GetDpiForWindow(hwnd);
            dpiX = dpiY = dpi == 0 ? 1 : dpi / 96.0;
        }

        var width = rect.Right - rect.Left;
        var height = rect.Bottom - rect.Top;
        if (width is <= 0 or > 16384 || height is <= 0 or > 16384) { error = "invalid_bounds"; return null; }

        var screenDc = GetDC(IntPtr.Zero);
        if (screenDc == IntPtr.Zero) { error = "no_screen_dc"; return null; }
        IntPtr memDc = IntPtr.Zero, bitmap = IntPtr.Zero, previous = IntPtr.Zero;
        try
        {
            memDc = CreateCompatibleDC(screenDc);
            bitmap = CreateCompatibleBitmap(screenDc, width, height);
            if (memDc == IntPtr.Zero || bitmap == IntPtr.Zero) { error = "gdi_resource_failed"; return null; }
            previous = SelectObject(memDc, bitmap);
            if (!BitBlt(memDc, 0, 0, width, height, screenDc, rect.Left, rect.Top, SrcCopy | CaptureBlt))
            {
                error = "bitblt_failed";
                return null;
            }
            var bmi = new BITMAPINFO
            {
                bmiHeader = new BITMAPINFOHEADER
                {
                    biSize = Marshal.SizeOf<BITMAPINFOHEADER>(),
                    biWidth = width,
                    biHeight = -height, // top-down
                    biPlanes = 1,
                    biBitCount = 32,
                    biCompression = 0
                }
            };
            var pixels = new byte[width * height * 4];
            if (GetDIBits(memDc, bitmap, 0, (uint)height, pixels, ref bmi, 0) == 0)
            {
                error = "getdibits_failed";
                return null;
            }
            var transform = new CoordinateTransform(1, 1, 0, 0, originX, originY, dpiX, dpiY);

            // 与 WGC 路径同一份隐私策略：被排除应用的可见区域涂黑，避免兜底路径泄露。
            var privacy = AgentPrivacyPolicy.Active;
            if (privacy.HasExclusions)
            {
                var excluded = PrivacyWindowScanner.ExcludedRects(privacy);
                if (excluded.Count > 0)
                {
                    var regions = excluded
                        .Select(r => WindowMasker.ToImageRegion(r.X, r.Y, r.X + r.Width, r.Y + r.Height, transform))
                        .ToArray();
                    WindowMasker.Apply(pixels, width, height, regions);
                }
            }

            return new CaptureFrame(
                Interlocked.Increment(ref _frameId),
                DateTimeOffset.UtcNow,
                sourceVersion,
                source.Id,
                width,
                height,
                transform,
                pixels);
        }
        catch (Exception ex)
        {
            error = ex.GetType().Name;
            return null;
        }
        finally
        {
            if (previous != IntPtr.Zero && memDc != IntPtr.Zero) SelectObject(memDc, previous);
            if (bitmap != IntPtr.Zero) DeleteObject(bitmap);
            if (memDc != IntPtr.Zero) DeleteDC(memDc);
            ReleaseDC(IntPtr.Zero, screenDc);
        }
    }

    [DllImport("user32.dll")] private static extern IntPtr GetDC(IntPtr hWnd);
    [DllImport("user32.dll")] private static extern int ReleaseDC(IntPtr hWnd, IntPtr hDC);
    [DllImport("user32.dll")] private static extern IntPtr MonitorFromPoint(POINT pt, uint flags);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern bool GetMonitorInfo(IntPtr hMonitor, ref MONITORINFO lpmi);
    [DllImport("user32.dll")] private static extern bool GetWindowRect(IntPtr hWnd, out RECT lpRect);
    [DllImport("user32.dll")] private static extern uint GetDpiForWindow(IntPtr hwnd);
    [DllImport("user32.dll")] private static extern uint GetDpiForSystem();
    [DllImport("gdi32.dll")] private static extern IntPtr CreateCompatibleDC(IntPtr hdc);
    [DllImport("gdi32.dll")] private static extern bool DeleteDC(IntPtr hdc);
    [DllImport("gdi32.dll")] private static extern IntPtr CreateCompatibleBitmap(IntPtr hdc, int width, int height);
    [DllImport("gdi32.dll")] private static extern IntPtr SelectObject(IntPtr hdc, IntPtr obj);
    [DllImport("gdi32.dll")] private static extern bool DeleteObject(IntPtr obj);
    [DllImport("gdi32.dll")]
    private static extern bool BitBlt(IntPtr dst, int x, int y, int width, int height, IntPtr src, int sx, int sy, uint rop);
    [DllImport("gdi32.dll")]
    private static extern int GetDIBits(IntPtr hdc, IntPtr hbitmap, uint start, uint lines, byte[] bits, ref BITMAPINFO bmi, uint usage);

    [StructLayout(LayoutKind.Sequential)] private struct POINT { public int X, Y; }
    [StructLayout(LayoutKind.Sequential)] private struct RECT { public int Left, Top, Right, Bottom; }
    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct MONITORINFO { public int cbSize; public RECT rcMonitor, rcWork; public uint dwFlags; }
    [StructLayout(LayoutKind.Sequential)]
    private struct BITMAPINFOHEADER
    {
        public int biSize;
        public int biWidth;
        public int biHeight;
        public short biPlanes;
        public short biBitCount;
        public int biCompression;
        public int biSizeImage;
        public int biXPelsPerMeter;
        public int biYPelsPerMeter;
        public int biClrUsed;
        public int biClrImportant;
    }
    [StructLayout(LayoutKind.Sequential)]
    private struct BITMAPINFO
    {
        public BITMAPINFOHEADER bmiHeader;
    }
}

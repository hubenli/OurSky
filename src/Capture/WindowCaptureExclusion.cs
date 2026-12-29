using System.Runtime.InteropServices;

namespace OurSky.Capture;

/// <summary>将助手自身窗口排除出屏幕采集（WDA_EXCLUDEFROMCAPTURE）。</summary>
public static class WindowCaptureExclusion
{
    private const uint WdaExcludeFromCapture = 0x00000011;

    public static bool TryExcludeFromCapture(IntPtr hwnd)
    {
        if (hwnd == IntPtr.Zero) return false;
        return SetWindowDisplayAffinity(hwnd, WdaExcludeFromCapture);
    }

    [DllImport("user32.dll")]
    private static extern bool SetWindowDisplayAffinity(IntPtr hwnd, uint dwAffinity);
}
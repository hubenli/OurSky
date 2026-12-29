using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using OurSky.Capture;

namespace OurSky.Desktop;

internal static class PassiveOverlay
{
    private const int ExtendedStyle = -20;
    private const int Transparent = 0x00000020;
    private const int ToolWindow = 0x00000080;
    private const int NoActivate = 0x08000000;

    public static void Configure(Window window)
    {
        var handle = new WindowInteropHelper(window).Handle;
        var style = GetWindowLong(handle, ExtendedStyle);
        _ = SetWindowLong(handle, ExtendedStyle, style | Transparent | ToolWindow | NoActivate);
        WindowCaptureExclusion.TryExcludeFromCapture(handle);
    }

    [DllImport("user32.dll")]
    private static extern int GetWindowLong(IntPtr hWnd, int nIndex);

    [DllImport("user32.dll")]
    private static extern int SetWindowLong(IntPtr hWnd, int nIndex, int dwNewLong);
}

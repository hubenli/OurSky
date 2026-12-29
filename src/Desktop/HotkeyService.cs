using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using Microsoft.Extensions.Logging;

namespace OurSky.Desktop;

public sealed class HotkeyRegistrationResult
{
    public required bool Success { get; init; }
    public required string GestureDisplay { get; init; }
    public string? FailureReason { get; init; }
}

/// <summary>全局快捷键：注册失败时给出冲突提示，应用仍保留可见入口（C1.2）。</summary>
public interface IHotkeyService : IDisposable
{
    HotkeyRegistrationResult LastResult { get; }
    event EventHandler? ToggleRequested;
    HotkeyRegistrationResult TryRegisterToggleHotkey(Window window);
}

public sealed class HotkeyService : IHotkeyService
{
    private const int HotkeyId = 0x4F53; // 'OS'
    private const uint ModControl = 0x0002;
    private const uint ModShift = 0x0004;
    private const uint VkSpace = 0x20;

    private readonly ILogger<HotkeyService> _logger;
    private HwndSource? _source;
    private bool _registered;

    public HotkeyService(ILogger<HotkeyService> logger)
    {
        _logger = logger;
        LastResult = new HotkeyRegistrationResult
        {
            Success = false,
            GestureDisplay = "Ctrl+Shift+Space",
            FailureReason = "尚未注册"
        };
    }

    public HotkeyRegistrationResult LastResult { get; private set; }

    public event EventHandler? ToggleRequested;

    public HotkeyRegistrationResult TryRegisterToggleHotkey(Window window)
    {
        ArgumentNullException.ThrowIfNull(window);
        var helper = new WindowInteropHelper(window);
        if (helper.Handle == IntPtr.Zero)
        {
            helper.EnsureHandle();
        }

        _source?.RemoveHook(WndProc);
        _source = HwndSource.FromHwnd(helper.Handle);
        _source?.AddHook(WndProc);

        if (_registered)
        {
            UnregisterHotKey(helper.Handle, HotkeyId);
            _registered = false;
        }

        var ok = RegisterHotKey(helper.Handle, HotkeyId, ModControl | ModShift, VkSpace);
        if (ok)
        {
            _registered = true;
            LastResult = new HotkeyRegistrationResult
            {
                Success = true,
                GestureDisplay = "Ctrl+Shift+Space"
            };
            _logger.LogInformation("Registered hotkey Ctrl+Shift+Space");
        }
        else
        {
            var err = Marshal.GetLastWin32Error();
            LastResult = new HotkeyRegistrationResult
            {
                Success = false,
                GestureDisplay = "Ctrl+Shift+Space",
                FailureReason = $"快捷键不可用（已被占用或注册失败，Win32={err}）。请使用窗口上的按钮唤起。"
            };
            _logger.LogWarning("Hotkey registration failed win32={Error}", err);
        }

        return LastResult;
    }

    private IntPtr WndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        const int wmHotkey = 0x0312;
        if (msg == wmHotkey && wParam.ToInt32() == HotkeyId)
        {
            ToggleRequested?.Invoke(this, EventArgs.Empty);
            handled = true;
        }

        return IntPtr.Zero;
    }

    public void Dispose()
    {
        if (_source is not null)
        {
            var hwnd = _source.Handle;
            if (_registered && hwnd != IntPtr.Zero)
            {
                UnregisterHotKey(hwnd, HotkeyId);
                _registered = false;
            }

            _source.RemoveHook(WndProc);
            _source = null;
        }
    }

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool RegisterHotKey(IntPtr hWnd, int id, uint fsModifiers, uint vk);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool UnregisterHotKey(IntPtr hWnd, int id);
}

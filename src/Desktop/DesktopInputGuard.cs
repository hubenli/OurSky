using System.Runtime.InteropServices;
using System.Windows.Threading;

namespace OurSky.Desktop;

/// <summary>仅在会话或任务期间监听 Esc。鼠标只在控制应用期间订阅，不移动指针或屏蔽系统输入。</summary>
internal sealed class DesktopInputGuard(IntPtr hwnd, Action stop, Action yieldToMouse) : IDisposable
{
    private const int EscHotkey = 0x4F54;
    private const int Escape = 0x1B;
    private bool _active;
    private bool _registered;
    private bool _mouse;
    private bool _buttonDown;
    private DispatcherTimer? _poll;

    public void SetActive(bool active)
    {
        if (_active == active) return;
        _active = active;
        if (active)
        {
            _registered = RegisterHotKey(hwnd, EscHotkey, 0x4000, Escape);
            if (!_registered)
            {
                _poll = new DispatcherTimer(TimeSpan.FromMilliseconds(20), DispatcherPriority.Input,
                    (_, _) => { if (_active && GetAsyncKeyState(Escape) < 0) stop(); }, Dispatcher.CurrentDispatcher);
            }
        }
        else
        {
            if (_registered) UnregisterHotKey(hwnd, EscHotkey);
            _registered = false;
            _poll?.Stop();
            _poll = null;
        }
    }

    public bool WatchMouse(bool watch)
    {
        if (_mouse == watch) return true;
        var device = new RawDevice(1, 2, watch ? 0x100u : 1u, watch ? hwnd : IntPtr.Zero);
        if (!RegisterRawInputDevices(ref device, 1, (uint)Marshal.SizeOf<RawDevice>())) return false;
        _mouse = watch;
        _buttonDown = false;
        return true;
    }

    public bool Handle(int message, IntPtr wParam, IntPtr lParam)
    {
        if (message == 0x0312 && wParam == EscHotkey && _active)
        {
            stop();
            return true;
        }
        if (message == 0x00FF && _mouse)
        {
            var size = (uint)Marshal.SizeOf<RawMouseInput>();
            var read = GetRawInputData(lParam, 0x10000003, out var data, ref size, (uint)Marshal.SizeOf<RawHeader>());
            // OurSky 自己注入的物理指针事件带标记，不算用户接管；用户真实鼠标仍按原规则暂停让行。
            if (OurSky.Automation.Execution.MouseInjector.IsInjecting && data.Header.Device == IntPtr.Zero
                || data.ExtraInfo == OurSky.Automation.Execution.MouseInjector.Marker) return false;
            // 只对已检测到的拖动计算松开时间，避免确认按钮抬起误触。
            var down = (data.Buttons & 0x0155) != 0;
            var release = (data.Buttons & 0x02AA) != 0 && _buttonDown;
            if (down) _buttonDown = true;
            if (release) _buttonDown = false;
            if (read == uint.MaxValue || data.Header.Type == 0 &&
                (data.X != 0 || data.Y != 0 || down || release || (data.Buttons & 0x0C00) != 0))
                yieldToMouse();
        }
        return false; // WM_INPUT 仍交给 DefWindowProc 清理
    }

    public void Dispose()
    {
        WatchMouse(false);
        SetActive(false);
    }

    [StructLayout(LayoutKind.Sequential)]
    private readonly record struct RawDevice(ushort UsagePage, ushort Usage, uint Flags, IntPtr Target);
    [StructLayout(LayoutKind.Sequential)]
    private struct RawHeader
    {
        public uint Type, Size;
        public IntPtr Device, Param;
    }
    [StructLayout(LayoutKind.Sequential)]
    private struct RawMouseInput
    {
        public RawHeader Header;
        public uint Flags, Buttons, RawButtons;
        public int X, Y;
        public uint ExtraInfo;
    }

    [DllImport("user32.dll")] private static extern bool RegisterHotKey(IntPtr hwnd, int id, uint modifiers, uint vk);
    [DllImport("user32.dll")] private static extern bool UnregisterHotKey(IntPtr hwnd, int id);
    [DllImport("user32.dll")] private static extern short GetAsyncKeyState(int vk);
    [DllImport("user32.dll")] private static extern bool RegisterRawInputDevices(ref RawDevice device, uint count, uint size);
    [DllImport("user32.dll")] private static extern uint GetRawInputData(IntPtr raw, uint command, out RawMouseInput data, ref uint size, uint headerSize);
}

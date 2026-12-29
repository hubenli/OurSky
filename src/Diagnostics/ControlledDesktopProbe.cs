using System.Runtime.InteropServices;
using System.Text;
using System.Windows.Automation;

namespace OurSky.Diagnostics;

/// <summary>受控测试窗上的 UIA 查询与受限 SendInput（C1.4）。不向外部窗口注入。</summary>
public static class ControlledDesktopProbe
{
    public sealed record UiaProbeResult(bool Ok, string Detail);
    public sealed record SendInputProbeResult(bool Ok, string Detail);

    public static UiaProbeResult ProbeUiaOnControlledWindow()
    {
        IntPtr hwnd = IntPtr.Zero;
        try
        {
            hwnd = CreateTestEditWindow("OurSky-UIA-Probe");
            if (hwnd == IntPtr.Zero)
            {
                return new UiaProbeResult(false, "未能创建受控测试窗");
            }

            ShowWindow(hwnd, 5);
            var element = AutomationElement.FromHandle(hwnd);
            if (element is null)
            {
                return new UiaProbeResult(false, "AutomationElement.FromHandle 返回 null");
            }

            var name = element.Current.Name ?? string.Empty;
            var ct = element.Current.ControlType?.ProgrammaticName ?? "?";
            var edit = element.FindFirst(
                TreeScope.Descendants,
                new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.Edit));

            var editInfo = edit is null ? "no-edit" : ("edit-bounds=" + edit.Current.BoundingRectangle);
            return new UiaProbeResult(
                true,
                "Root Name=[" + name + "], ControlType=" + ct + "; " + editInfo + "; WindowBounds=" + element.Current.BoundingRectangle);
        }
        catch (Exception ex)
        {
            return new UiaProbeResult(false, ex.GetType().Name + ": " + ex.Message);
        }
        finally
        {
            if (hwnd != IntPtr.Zero) DestroyWindow(hwnd);
        }
    }

    public static SendInputProbeResult ProbeRestrictedSendInput()
    {
        IntPtr hwnd = IntPtr.Zero;
        try
        {
            hwnd = CreateTestEditWindow("OurSky-SendInput-Probe");
            if (hwnd == IntPtr.Zero)
            {
                return new SendInputProbeResult(false, "未能创建受控测试窗");
            }

            ShowWindow(hwnd, 5);
            var edit = FindWindowEx(hwnd, IntPtr.Zero, "EDIT", null);
            if (edit == IntPtr.Zero)
            {
                return new SendInputProbeResult(false, "未找到 EDIT 子控件");
            }

            SetForegroundWindow(hwnd);
            SetFocus(edit);

            var marker = "OS" + DateTime.Now.ToString("HHmmss");
            SendMessage(edit, 0x000C, IntPtr.Zero, string.Empty);

            string sendInputStatus;
            try
            {
                SendUnicode(marker);
                sendInputStatus = "SendInput-UNICODE ok";
            }
            catch (Exception ex)
            {
                sendInputStatus = "SendInput fail: " + ex.Message;
            }

            foreach (var ch in marker)
            {
                SendMessage(edit, 0x0102, (IntPtr)ch, IntPtr.Zero);
            }

            Thread.Sleep(50);
            var sb = new StringBuilder(256);
            SendMessage(edit, 0x000D, (IntPtr)sb.Capacity, sb);
            var text = sb.ToString();
            var ok = text.Contains(marker, StringComparison.Ordinal);
            return new SendInputProbeResult(
                ok,
                "status=[" + sendInputStatus + "]; readback=[" + text + "]; marker=[" + marker + "]");
        }
        catch (Exception ex)
        {
            return new SendInputProbeResult(false, ex.GetType().Name + ": " + ex.Message);
        }
        finally
        {
            if (hwnd != IntPtr.Zero) DestroyWindow(hwnd);
        }
    }

    private static void SendUnicode(string text)
    {
        var inputs = new INPUT[text.Length * 2];
        var idx = 0;
        foreach (var ch in text)
        {
            inputs[idx++] = Key(ch, keyUp: false);
            inputs[idx++] = Key(ch, keyUp: true);
        }

        var size = Marshal.SizeOf<INPUT>();
        var sent = SendInput((uint)inputs.Length, inputs, size);
        if (sent != (uint)inputs.Length)
        {
            var err = Marshal.GetLastWin32Error();
            throw new InvalidOperationException("SendInput sent=" + sent + "/" + inputs.Length + " cbSize=" + size + " err=" + err);
        }
    }

    private static INPUT Key(char ch, bool keyUp)
    {
        return new INPUT
        {
            type = 1,
            U = new InputUnion
            {
                ki = new KEYBDINPUT
                {
                    wVk = 0,
                    wScan = ch,
                    dwFlags = keyUp ? 0x0004u | 0x0002u : 0x0004u,
                    time = 0,
                    dwExtraInfo = IntPtr.Zero
                }
            }
        };
    }

    private static IntPtr CreateTestEditWindow(string title)
    {
        var className = "OurSkyProbeHost";
        var wc = new WNDCLASS
        {
            lpfnWndProc = Marshal.GetFunctionPointerForDelegate(WndProcKeepAlive),
            hInstance = GetModuleHandle(null),
            lpszClassName = className,
            hbrBackground = (IntPtr)6
        };
        RegisterClass(ref wc);
        var hwnd = CreateWindowEx(
            0, className, title, 0x00CF0000,
            80, 80, 420, 200,
            IntPtr.Zero, IntPtr.Zero, wc.hInstance, IntPtr.Zero);
        if (hwnd == IntPtr.Zero) return IntPtr.Zero;

        CreateWindowEx(
            0x00000200, "EDIT", string.Empty, 0x50010080,
            12, 40, 380, 28,
            hwnd, IntPtr.Zero, wc.hInstance, IntPtr.Zero);
        return hwnd;
    }

    private static readonly WndProcDelegate WndProcKeepAlive = (h, m, w, l) => DefWindowProc(h, m, w, l);
    private delegate IntPtr WndProcDelegate(IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern uint SendInput(uint nInputs, INPUT[] pInputs, int cbSize);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern IntPtr SendMessage(IntPtr hWnd, uint msg, IntPtr wParam, string lParam);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern IntPtr SendMessage(IntPtr hWnd, uint msg, IntPtr wParam, StringBuilder lParam);

    [DllImport("user32.dll")]
    private static extern IntPtr SendMessage(IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern IntPtr FindWindowEx(IntPtr hwndParent, IntPtr hwndChildAfter, string? lpszClass, string? lpszWindow);

    [DllImport("user32.dll")] private static extern bool SetForegroundWindow(IntPtr hWnd);
    [DllImport("user32.dll")] private static extern IntPtr SetFocus(IntPtr hWnd);
    [DllImport("user32.dll")] private static extern bool ShowWindow(IntPtr hWnd, int nCmdShow);
    [DllImport("user32.dll")] private static extern bool DestroyWindow(IntPtr hWnd);
    [DllImport("user32.dll")] private static extern IntPtr DefWindowProc(IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern ushort RegisterClass(ref WNDCLASS lpWndClass);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern IntPtr CreateWindowEx(
        int dwExStyle, string lpClassName, string lpWindowName, uint dwStyle,
        int x, int y, int nWidth, int nHeight, IntPtr hWndParent, IntPtr hMenu, IntPtr hInstance, IntPtr lpParam);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
    private static extern IntPtr GetModuleHandle(string? lpModuleName);

    [StructLayout(LayoutKind.Sequential)]
    private struct INPUT
    {
        public uint type;
        public InputUnion U;
    }

    [StructLayout(LayoutKind.Explicit)]
    private struct InputUnion
    {
        [FieldOffset(0)] public MOUSEINPUT mi;
        [FieldOffset(0)] public KEYBDINPUT ki;
        [FieldOffset(0)] public HARDWAREINPUT hi;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MOUSEINPUT
    {
        public int dx;
        public int dy;
        public uint mouseData;
        public uint dwFlags;
        public uint time;
        public IntPtr dwExtraInfo;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct KEYBDINPUT
    {
        public ushort wVk;
        public ushort wScan;
        public uint dwFlags;
        public uint time;
        public IntPtr dwExtraInfo;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct HARDWAREINPUT
    {
        public uint uMsg;
        public ushort wParamL;
        public ushort wParamH;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct WNDCLASS
    {
        public uint style;
        public IntPtr lpfnWndProc;
        public int cbClsExtra;
        public int cbWndExtra;
        public IntPtr hInstance;
        public IntPtr hIcon;
        public IntPtr hCursor;
        public IntPtr hbrBackground;
        public string? lpszMenuName;
        public string lpszClassName;
    }
}

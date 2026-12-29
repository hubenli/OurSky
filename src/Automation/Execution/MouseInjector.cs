using System.Runtime.InteropServices;

namespace OurSky.Automation.Execution;

/// <summary>
/// 真实指针输入后备。浏览器页面、画图等自绘/非 Invoke 控件不响应窗口消息时，必须用系统鼠标事件。
/// 每次注入都带固定 dwExtraInfo 标记，本进程的鼠标接管监视器据此区分“机器人自己产生的移动”和用户操作。
/// </summary>
internal static class MouseInjector
{
    internal static readonly nuint Marker = 0x4F555253; // "OURS"
    private const uint Move = 0x0001, LeftDown = 0x0002, LeftUp = 0x0004, RightDown = 0x0008, RightUp = 0x0010;
    private const uint Wheel = 0x0800, VirtualDesk = 0x4000, Absolute = 0x8000;
    private static int _injecting;

    /// <summary>注入期间忽略原始鼠标输入，防止 OurSky 把自己的拖动画线误当作“用户接管”。</summary>
    internal static bool IsInjecting => Volatile.Read(ref _injecting) > 0;

    private static void Check(CancellationToken token, Func<bool>? valid)
    {
        token.ThrowIfCancellationRequested();
        if (valid?.Invoke() == false) throw new InvalidOperationException("鼠标接管或窗口改变，原动作可能已部分完成，重新观察后再决定。");
    }

    public static void Click(int screenX, int screenY, string kind, CancellationToken token, Func<bool>? valid = null)
    {
        Interlocked.Increment(ref _injecting);
        try
        {
            Check(token, valid);
            MovePointer(screenX, screenY);
            // Chromium/自绘控件依赖真实命中测试与指针位置。短暂停顿让悬停/目标状态稳定，再注入按下/抬起。
            Thread.Sleep(MouseSpeedPolicy.Scale(35));
            Check(token, valid);
            if (kind == "RightClick")
            {
                Send(RightDown, 0, 0, 0, screenX, screenY);
                Thread.Sleep(MouseSpeedPolicy.Scale(30));
                Send(RightUp, 0, 0, 0, screenX, screenY);
                return;
            }
            Send(LeftDown, 0, 0, 0, screenX, screenY);
            Thread.Sleep(MouseSpeedPolicy.Scale(35));
            Send(LeftUp, 0, 0, 0, screenX, screenY);
            if (kind == "DoubleClick")
            {
                Thread.Sleep(MouseSpeedPolicy.Scale(75));
                Check(token, valid);
                Send(LeftDown, 0, 0, 0, screenX, screenY);
                Thread.Sleep(MouseSpeedPolicy.Scale(35));
                Send(LeftUp, 0, 0, 0, screenX, screenY);
            }
            Thread.Sleep(MouseSpeedPolicy.Scale(20));
        }
        finally
        {
            Interlocked.Decrement(ref _injecting);
        }
    }

    public static void Drag(int startX, int startY, int endX, int endY, CancellationToken token, Func<bool>? valid = null)
        => Stroke([(startX, startY), (endX, endY)], token, valid, true);

    /// <summary>一次连续按下和松开。只在模型指定的相邻点之间插值，不生成任何图形。</summary>
    public static void Stroke(IReadOnlyList<(int X, int Y)> points, CancellationToken token, Func<bool>? valid, bool slow = false)
    {
        if (points.Count < 2) throw new ArgumentException("每笔至少需要两个点。");
        var (startX, startY) = points[0];
        Interlocked.Increment(ref _injecting);
        try
        {
            Check(token, valid);
            MovePointer(startX, startY);
            Thread.Sleep(MouseSpeedPolicy.Scale(95));
            Check(token, valid);
            Send(LeftDown, 0, 0, 0, startX, startY);
            try
            {
                Thread.Sleep(MouseSpeedPolicy.Scale(24));
                for (var j = 1; j < points.Count; j++)
                {
                    var (x0, y0) = points[j - 1];
                    var (x1, y1) = points[j];
                    var steps = InterpolationSteps(x1 - x0, y1 - y0, slow);
                    for (int i = 1; i <= steps; i++)
                    {
                        Check(token, valid);
                        var x = x0 + (x1 - x0) * i / steps;
                        var y = y0 + (y1 - y0) * i / steps;
                        Send(Move | Absolute | VirtualDesk | 0x2000, 0, AbsoluteX(x), AbsoluteY(y), x, y);
                        Thread.Sleep(MouseSpeedPolicy.Scale(slow ? 12 : 7));
                    }
                    if (!slow) Thread.Sleep(MouseSpeedPolicy.Scale(10));
                }
                Thread.Sleep(MouseSpeedPolicy.Scale(35));
            }
            finally
            {
                Send(LeftUp, 0, 0, 0, points[^1].X, points[^1].Y);
            }
            Thread.Sleep(MouseSpeedPolicy.Scale(25));
        }
        finally
        {
            Interlocked.Decrement(ref _injecting);
        }
    }

    /// <summary>
    /// 相邻点插值次数：慢速拖动固定 20 步；普通手绘按 14px 间距，已经足够密的输入直接发送原始点，
    /// 不再为短线段强插两步（日志复盘：400 点构图大量 1..14px 线段被重复插值白白等待）。
    /// </summary>
    internal static int InterpolationSteps(int dx, int dy, bool slow = false)
        => slow ? 20 : Math.Clamp((int)Math.Ceiling(Math.Max(Math.Abs(dx), Math.Abs(dy)) / 14d), 1, 160);

    public static void Scroll(int screenX, int screenY, int units, CancellationToken token, Func<bool>? valid = null)
    {
        Interlocked.Increment(ref _injecting);
        try
        {
            Check(token, valid);
            MovePointer(screenX, screenY);
            Thread.Sleep(MouseSpeedPolicy.Scale(35));
            Check(token, valid);
            var notches = (uint)(units * 120);
            Send(Wheel, notches, 0, 0, screenX, screenY);
            Thread.Sleep(MouseSpeedPolicy.Scale(20));
        }
        finally
        {
            Interlocked.Decrement(ref _injecting);
        }
    }

    private static void MovePointer(int screenX, int screenY)
    {
        if (!SetCursorPos(screenX, screenY)) throw new InvalidOperationException("无法把指针定位到真实目标。");
    }

    private static int AbsoluteX(int x) => (int)Math.Round((x - GetSystemMetrics(76)) * 65535.0 / Math.Max(1, GetSystemMetrics(78) - 1));
    private static int AbsoluteY(int y) => (int)Math.Round((y - GetSystemMetrics(77)) * 65535.0 / Math.Max(1, GetSystemMetrics(79) - 1));

    private static void Send(uint flags, uint mouseData, int dx, int dy, int screenX, int screenY)
    {
        var input = new Input
        {
            Type = 0,
            Mouse = new MouseInput
            {
                Dx = dx,
                Dy = dy,
                MouseData = mouseData,
                Flags = flags,
                Time = 0,
                ExtraInfo = Marker
            }
        };
        var sent = SendInput(1, [input], Marshal.SizeOf<Input>());
        if (sent != 1) throw new InvalidOperationException("Windows 未接受真实指针输入，已停止且不会重放。");
    }


    [StructLayout(LayoutKind.Sequential)]
    private struct MouseInput
    {
        public int Dx, Dy;
        public uint MouseData, Flags, Time;
        public nuint ExtraInfo;
    }

    [StructLayout(LayoutKind.Explicit, Size = 40)]
    private struct Input
    {
        [FieldOffset(0)] public uint Type;
        [FieldOffset(8)] public MouseInput Mouse;
    }

    [DllImport("user32.dll", SetLastError = true)] private static extern bool SetCursorPos(int x, int y);
    [DllImport("user32.dll", SetLastError = true)] private static extern uint SendInput(uint count, Input[] input, int size);
    [DllImport("user32.dll")] private static extern int GetSystemMetrics(int index);
}

using OurSky.Agent;

namespace OurSky.Automation.Execution;

/// <summary>反复尝试稳健置前并确认，解决刚启动应用或恢复窗口时单次 SetForegroundWindow 失败造成的假失败。</summary>
internal sealed class WindowFocusRetrier
{
    private readonly Func<IntPtr> _foreground;
    private readonly Func<IntPtr, bool> _activate;
    private readonly Func<TimeSpan, CancellationToken, Task> _delay;
    private readonly int _attempts;
    private readonly int _delayMs;

    internal WindowFocusRetrier(Func<IntPtr> foreground, Func<IntPtr, bool> activate,
        Func<TimeSpan, CancellationToken, Task>? delay = null, int attempts = 8, int delayMs = 120)
    {
        _foreground = foreground;
        _activate = activate;
        _delay = delay ?? Task.Delay;
        _attempts = Math.Max(1, attempts);
        _delayMs = Math.Max(1, delayMs);
    }

    internal async Task<bool> EnsureForegroundAsync(IntPtr hwnd, CancellationToken token)
    {
        if (hwnd == IntPtr.Zero) return false;
        if (_foreground() == hwnd) return true;
        for (var attempt = 0; attempt < _attempts; attempt++)
        {
            token.ThrowIfCancellationRequested();
            _activate(hwnd);
            await _delay(TimeSpan.FromMilliseconds(_delayMs), token).ConfigureAwait(false);
            if (_foreground() == hwnd) return true;
        }
        return _foreground() == hwnd;
    }

    /// <summary>C-1：按动作速度档位取聚焦重试参数（默认 Balanced 即原实现：8 次 × 120 ms）。</summary>
    internal static WindowFocusRetrier System
    {
        get
        {
            var speed = AgentSpeedPolicy.ActionSpeed;
            return new(DesktopController.GetForegroundWindow, DesktopController.ActivateWindow,
                attempts: AgentSpeedPolicy.FocusRetryAttempts(speed),
                delayMs: AgentSpeedPolicy.FocusRetryDelayMs(speed));
        }
    }
}

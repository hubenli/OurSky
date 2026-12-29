using System.Runtime.InteropServices;

namespace OurSky.Automation.Execution;

/// <summary>用户优先。只在操作期间记录最后一次输入的时间和版本，不保留鼠标轨迹。</summary>
internal sealed class MousePriority
{
    internal static readonly TimeSpan Settle = TimeSpan.FromMilliseconds(1500);
    private readonly TimeProvider _time;
    private readonly Func<bool> _held;
    private long _lastInput;
    private int _revision;
    private volatile bool _paused;
    public event Action? Changed;
    public bool Paused => _paused;
    public int Revision => Volatile.Read(ref _revision);

    public MousePriority() : this(TimeProvider.System, ButtonHeld) { }
    internal MousePriority(TimeProvider time, Func<bool> held) => (_time, _held) = (time, held);

    // 由窗口消息线程调用。每次活动重置安静时间，等待过程中不丢弃任务授权。
    public void Notify()
    {
        _lastInput = _time.GetTimestamp();
        Interlocked.Increment(ref _revision);
        if (_paused) return;
        _paused = true;
        Changed?.Invoke();
    }

    public void Reset()
    {
        if (!_paused) return;
        _paused = false;
        Changed?.Invoke();
    }

    public async Task WaitAsync(CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        while (_paused)
        {
            var remaining = Settle - _time.GetElapsedTime(_lastInput);
            if (remaining > TimeSpan.Zero)
                await Task.Delay(remaining, _time, token);
            else if (_held())
            {
                _lastInput = _time.GetTimestamp();
                await Task.Delay(TimeSpan.FromMilliseconds(80), _time, token);
            }
            else Reset();
            token.ThrowIfCancellationRequested();
        }
    }

    // 派发前再次核对，在 UIA 查询期间有鼠标接管时丢弃查询结果。
    public void RequireUnchanged(int revision)
    {
        if (_paused || revision != Revision) throw new MouseRecheckException();
    }

    private static bool ButtonHeld() => GetAsyncKeyState(1) < 0 || GetAsyncKeyState(2) < 0
        || GetAsyncKeyState(4) < 0 || GetAsyncKeyState(5) < 0 || GetAsyncKeyState(6) < 0;

    [DllImport("user32.dll")] private static extern short GetAsyncKeyState(int key);
}

/// <summary>只能在当前动作尚未派发时抛出。调用者须重读目标，不可重放已派发的动作。</summary>
internal sealed class MouseRecheckException : Exception;

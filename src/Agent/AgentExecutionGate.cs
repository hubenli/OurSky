namespace OurSky.Agent;

/// <summary>
/// 「边听边做」安全点门控：语音起音时 <see cref="Hold"/>，最终转写分类完成后 <see cref="Release"/>（或到时自动放行）。
/// <see cref="AgentLoop"/> 在每轮模型调用前与每次工具派发前 await <see cref="WaitAsync"/>，
/// 保证用户说话期间不开始新的模型回合、不派发新工具；在途调用不撤回、不重放。
/// 门控有上限（Hold 时给定），避免语音识别失败或漏放行把任务卡死。
/// </summary>
internal sealed class AgentExecutionGate
{
    private readonly object _lock = new();
    private TaskCompletionSource? _released;
    private long _deadlineMs;
    private bool _held;

    public bool IsHeld
    {
        get { lock (_lock) return _held; }
    }

    /// <summary>开始按住；<paramref name="max"/> 为上限，到期自动放行。重复调用会把到期时间顺延为「现在 + max」。</summary>
    public void Hold(TimeSpan max)
    {
        var duration = max > TimeSpan.Zero ? max : TimeSpan.FromMilliseconds(1);
        lock (_lock)
        {
            _held = true;
            _deadlineMs = Environment.TickCount64 + (long)Math.Min(int.MaxValue, duration.TotalMilliseconds);
            _released ??= new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        }
    }

    /// <summary>放行；重复调用幂等。</summary>
    public void Release()
    {
        TaskCompletionSource? released;
        lock (_lock)
        {
            _held = false;
            released = _released;
            _released = null;
        }
        released?.TrySetResult();
    }

    /// <summary>安全点等待：未按住时立即返回；按住时等待 Release 或超时；<paramref name="token"/> 取消时抛出。</summary>
    public async Task WaitAsync(CancellationToken token)
    {
        while (true)
        {
            Task wait;
            int remainingMs;
            lock (_lock)
            {
                if (!_held) return;
                var remaining = _deadlineMs - Environment.TickCount64;
                if (remaining <= 0)
                {
                    _held = false;
                    var expired = _released;
                    _released = null;
                    expired?.TrySetResult();
                    return;
                }
                remainingMs = (int)Math.Min(int.MaxValue, remaining);
                wait = _released!.Task;
            }

            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
            timeout.CancelAfter(remainingMs);
            try
            {
                await wait.WaitAsync(timeout.Token).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                token.ThrowIfCancellationRequested();
                // 超时：回到循环重新判定（可能已 Release，或已到期）。
            }
        }
    }
}

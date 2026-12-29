namespace OurSky.Automation.Execution;

/// <summary>
/// 仅实际派发桌面动作或受控演示时递增。视觉提问和计划预览不得改变计数。
/// </summary>
public sealed class ActionExecutionCounter
{
    private long _count;

    public long Count => Interlocked.Read(ref _count);

    /// <summary>仅供 P5 执行路径调用。P3 不得调用。</summary>
    public long Increment() => Interlocked.Increment(ref _count);

    public void Reset() => Interlocked.Exchange(ref _count, 0);
}

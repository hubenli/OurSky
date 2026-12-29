namespace OurSky.Agent;

/// <summary>
/// P2-B5 任务绑定：正在执行的桌面任务绑定「目标窗口/来源」，用户切换观察屏幕只影响
/// `see_screen` 与标注，不影响任务的目标窗口、也不取消任务（O-12）。
/// 纯数据结构，供主窗口与测试共用。
/// </summary>
internal sealed record TaskBinding(long WindowHandle, string? WindowTitle, long? SourceDisplayId)
{
    public static TaskBinding FromWindow(long handle, string? title) => new(handle, title, null);

    /// <summary>只替换「观察来源」，保持目标窗口不变：切屏时使用。</summary>
    public TaskBinding WithDisplay(long displayId) => this with { SourceDisplayId = displayId };

    /// <summary>切屏后任务目标是否仍然一致（窗口句柄不变）。</summary>
    public bool StillTargets(long windowHandle) => WindowHandle == windowHandle;
}

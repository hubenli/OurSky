// P2-B2 过渡：ControlledTestWindow 已标 [Obsolete]，本版本测试仍用；一个版本后随旧链删除。
#pragma warning disable CS0618
using System.Runtime.InteropServices;
using System.Text;
using OurSky.Automation.Execution;
using Xunit;

namespace OurSky.Tests.Unit;

/// <summary>
/// 回归：docs/05 曾记「窗口标题只保留首字符（原因未查明）」。
/// 2026-12-28 复查：WPF 窗口与 CreateWindowExW 窗口的 UTF-16 标题读写均完整；此处锁定受控窗标题可完整读回。
/// </summary>
public class ControlledTestWindowTitleTests
{
    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern int GetWindowText(IntPtr hWnd, StringBuilder text, int max);

    [Fact]
    public void WindowTitle_IsReadBackInFull_NotTruncated()
    {
        using var window = new ControlledTestWindow();
        Assert.True(window.IsAlive);
        var sb = new StringBuilder(256);
        var length = GetWindowText(window.Handle, sb, sb.Capacity);
        Assert.True(length > 0);
        var title = sb.ToString();
        Assert.StartsWith(ControlledTestWindow.TitlePrefix, title, StringComparison.Ordinal);
        // 标题形如 "<TitlePrefix>-<6 hex>"。
        Assert.Equal(ControlledTestWindow.TitlePrefix.Length + 7, title.Length);
    }
}

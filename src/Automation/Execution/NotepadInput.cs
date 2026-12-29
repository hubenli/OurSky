using System.IO;
using System.Runtime.InteropServices;
using System.Text;

namespace OurSky.Automation.Execution;

internal static class NotepadInput
{
    private const uint SetSelection = 0x00B1;
    private const uint GetSelection = 0x00B0;
    private const uint ReplaceSelection = 0x00C2;
    private const uint GetTextLength = 0x000E;
    private const uint GetText = 0x000D;
    private const uint AbortIfHung = 2;

    public static ExecutionResult Append(AppWindow target, string text, bool newlyOpened, CancellationToken token, Action beforeInput)
    {
        if (!Path.GetFileName(target.Path).Equals("notepad.exe", StringComparison.OrdinalIgnoreCase))
            return new(ExecutionOutcomeKind.Blocked, "当前目标不是 Windows 记事本。");

        var editors = new List<IntPtr>();
        EnumChildWindows(target.Handle, (child, _) =>
        {
            if (!IsWindowVisible(child) || !IsWindowEnabled(child)) return true;
            var cls = new StringBuilder(128);
            DesktopController.GetClassName(child, cls, cls.Capacity);
            if (cls.ToString() is "Edit" or "RichEditD2DPT" or "RichEditD2D") editors.Add(child);
            return true;
        }, IntPtr.Zero);

        if (editors.Count != 1)
            return new(ExecutionOutcomeKind.Blocked, "无法唯一定位记事本编辑区，请关闭查找框或弹窗后重试。");

        var edit = editors[0];
        bool Ready() => DesktopController.StillMatches(target) && DesktopController.SameDocument(target) && IsChild(target.Handle, edit)
            && IsWindowVisible(edit) && DesktopController.GetForegroundWindow() == target.Handle;
        token.ThrowIfCancellationRequested();
        if (!Ready() || !Send(edit, GetTextLength, 0, 0, out var before) || before > 2_000_000)
            return new(ExecutionOutcomeKind.Blocked, "无法核对记事本文档，已停止。");
        if (newlyOpened && before > 0)
            return new(ExecutionOutcomeKind.Blocked, "记事本恢复了已有文档，尚未输入。请核对文档后重新下达指令。");

        // 只向刚核对过的编辑区追加。避免覆盖原选区，也不依赖系统剪贴板和全局键盘输入。
        token.ThrowIfCancellationRequested();
        beforeInput();
        if (!Send(edit, SetSelection, int.MaxValue, int.MaxValue, out _)
            || SendMessageTimeout(edit, GetSelection, out var start, out var end, AbortIfHung, 500, out _) == IntPtr.Zero
            || start != end || (before > 0 && start == 0))
            return new(ExecutionOutcomeKind.Blocked, "无法定位到文档末尾。");
        token.ThrowIfCancellationRequested();
        if (!Ready()) return new(ExecutionOutcomeKind.Blocked, "记事本焦点已改变，已停止输入。");
        var value = text.ReplaceLineEndings("\r\n");
        token.ThrowIfCancellationRequested();
        beforeInput();
        if (SendMessageTimeout(edit, ReplaceSelection, 1, value, AbortIfHung, 500, out _) == IntPtr.Zero
            || !Send(edit, GetTextLength, 0, 0, out var after) || after <= before || after > 2_010_000)
            return new(ExecutionOutcomeKind.Unknown, "未确认追加结果，请查看记事本。");

        var content = new StringBuilder((int)after + 1);
        if (SendMessageTimeout(edit, GetText, content.Capacity, content, AbortIfHung, 500, out _) == IntPtr.Zero
            || !content.ToString().ReplaceLineEndings("\n").EndsWith(value.ReplaceLineEndings("\n"), StringComparison.Ordinal))
            return new(ExecutionOutcomeKind.Unknown, "未能核对文末内容，请查看记事本。");
        return new(ExecutionOutcomeKind.Succeeded, $"已在记事本末尾追加 {text.Length} 个字符。");
    }

    private static bool Send(IntPtr edit, uint msg, nint first, nint second, out nint result) =>
        SendMessageTimeout(edit, msg, first, second, AbortIfHung, 500, out result) != IntPtr.Zero;
    private delegate bool EnumProc(IntPtr window, IntPtr data);
    [DllImport("user32.dll")] private static extern bool EnumChildWindows(IntPtr parent, EnumProc callback, IntPtr data);
    [DllImport("user32.dll")] private static extern bool IsWindowVisible(IntPtr window);
    [DllImport("user32.dll")] private static extern bool IsWindowEnabled(IntPtr window);
    [DllImport("user32.dll")] private static extern bool IsChild(IntPtr parent, IntPtr child);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern IntPtr SendMessageTimeout(IntPtr hwnd, uint msg, out uint first, out uint second, uint flags, uint timeout, out nint result);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern IntPtr SendMessageTimeout(IntPtr hwnd, uint msg, nint first, nint second, uint flags, uint timeout, out nint result);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern IntPtr SendMessageTimeout(IntPtr hwnd, uint msg, nint first, string second, uint flags, uint timeout, out nint result);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern IntPtr SendMessageTimeout(IntPtr hwnd, uint msg, nint first, StringBuilder second, uint flags, uint timeout, out nint result);
}

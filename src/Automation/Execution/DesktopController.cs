using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;

namespace OurSky.Automation.Execution;

internal sealed record AppWindow(IntPtr Handle, uint ProcessId, string Path, string Title);
internal sealed record DesktopTask(DesktopCommand Command, string Executable, AppWindow? Window);

internal interface IDesktopController
{
    Task<DesktopTask> PrepareAsync(DesktopCommand command, CancellationToken token);
    Task<ExecutionResult> ExecuteAsync(DesktopTask task, CancellationToken token);
}

internal sealed class DesktopController(ActionExecutionCounter counter, MousePriority? priority = null) : IDesktopController
{
    private readonly MousePriority _mouse = priority ?? new();
    public Task<DesktopTask> PrepareAsync(DesktopCommand command, CancellationToken token)
        => Task.Run(() =>
        {
            token.ThrowIfCancellationRequested();
            if (command.Operation == DesktopOperation.OpenFolder)
            {
                var folder = ResolveFolder(command.Text);
                return new DesktopTask(command with { Text = folder }, "explorer.exe", null);
            }
            if (command.Operation == DesktopOperation.Navigate)
            {
                if (!BrowserNavigation.SafeWebUri(command.Text, out _))
                    throw new InvalidOperationException("请提供有效的 HTTP 或 HTTPS 网址。");
                if (command.AppName == BrowserNavigation.DefaultBrowser)
                    return new DesktopTask(command, "", null);
                var browser = InstalledApps.Resolve(command.AppName, token);
                return new DesktopTask(command, browser ?? throw new InvalidOperationException($"找不到 {command.AppName}，请检查浏览器安装。"), null);
            }
            var window = FindWindow(command.AppName);
            var path = window?.Path;
            if (path is null && command.Operation is DesktopOperation.Open or DesktopOperation.AppendText)
                path = InstalledApps.Resolve(command.AppName, token);
            // 开始菜单显示名常与实际 exe 不同。只接受 Resolve 已核实的本地快捷方式目标，后续按真实进程名查窗。
            if (path != null && window == null && command.Operation == DesktopOperation.Open &&
                !InstalledApps.Matches(command.AppName, Path.GetFileName(path)) && InstalledApps.CanonicalName(command.AppName) == null)
            {
                var program = Path.GetFileNameWithoutExtension(path);
                if (!InstalledApps.IsProgramName(program)) throw new InvalidOperationException("无效应用目标。");
                command = command with { AppName = program };
                window = FindWindow(program);
            }
            if (path is null)
                throw new InvalidOperationException(command.Operation is DesktopOperation.Open or DesktopOperation.AppendText
                    ? $"未找到 {command.AppName}，请检查安装位置或开始菜单中的快捷方式。"
                    : $"未找到可操作的{command.AppName}窗口。");
            return new DesktopTask(command, path, window);
        }, token);

    public async Task<ExecutionResult> ExecuteAsync(DesktopTask task, CancellationToken token)
    {
        await _mouse.WaitAsync(token);
        var command = task.Command;
        var window = task.Window;
        if (command.Operation == DesktopOperation.Navigate)
            return Navigate(task, token);
        if (command.Operation == DesktopOperation.OpenFolder)
        {
            var folder = ResolveFolder(command.Text);
            token.ThrowIfCancellationRequested();
            counter.Increment();
            using var explorer = Process.Start(new ProcessStartInfo(folder) { UseShellExecute = true, Verb = "open" });
            return new(ExecutionOutcomeKind.Succeeded, $"已请求打开文件夹「{folder}」。");
        }
        if (!Enum.IsDefined(command.Operation) || (command.Operation == DesktopOperation.AppendText
            && (command.AppName != "记事本" || string.IsNullOrWhiteSpace(command.Text))))
            return new(ExecutionOutcomeKind.Blocked, "不支持此操作或目标。");
        if (window is not null && (!StillMatches(window)
            || command.Operation == DesktopOperation.AppendText && !SameDocument(window)))
            return new(ExecutionOutcomeKind.Blocked, "目标窗口已变化，请重新下达指令。");

        if (window is null)
        {
            if (command.Operation is not (DesktopOperation.Open or DesktopOperation.AppendText)
                || !InstalledApps.IsValid(command.AppName, task.Executable))
                return new(ExecutionOutcomeKind.Blocked, "已确认的程序路径失效，请重新下达指令。");

            // 托盘应用可由原安装程序的单实例机制唤起。只派发一次，不传入用户文字或快捷方式参数。
            var isPackagedAlias = task.Executable.EndsWith(@"\Microsoft\WindowsApps\mspaint.exe", StringComparison.OrdinalIgnoreCase);
            var start = new ProcessStartInfo(task.Executable)
            {
                WorkingDirectory = Path.GetDirectoryName(task.Executable) ?? Environment.SystemDirectory,
                UseShellExecute = isPackagedAlias
            };
            if (isPackagedAlias)
            {
                // ShellExecute 只打开受信任的系统执行别名；不传任何用户文本、文件路径或参数。
                start.Verb = "open";
            }
            else
            {
                RemoveServiceKeys(start);
            }
            token.ThrowIfCancellationRequested();
            counter.Increment();
            using var process = Process.Start(start);
            if (process is null) return new(ExecutionOutcomeKind.Failed, $"Windows 未启动 {command.AppName}。");

            var deadline = Stopwatch.StartNew();
            while (window is null && deadline.Elapsed < TimeSpan.FromSeconds(7))
            {
                await Task.Delay(150, token);
                window = await Task.Run(() => FindWindow(command.AppName), token);
            }
            if (window is null)
                return new(ExecutionOutcomeKind.Unknown, $"已请求启动 {command.AppName}，暂未检测到窗口。请检查任务栏或托盘。");
            if (command.Operation == DesktopOperation.AppendText)
            {
                // 等待现代记事本恢复上次的标签。未经预览的旧文档不能接收新内容。
                await Task.Delay(450, token);
                var ready = await Task.Run(() => FindWindow(command.AppName), token);
                if (ready is null || ready.ProcessId != window.ProcessId || ready.Handle != window.Handle)
                    return new(ExecutionOutcomeKind.Blocked, "记事本窗口已变化，请确认目标后重新下达指令。");
                window = ready;
            }
        }

        await _mouse.WaitAsync(token);
        if (!StillMatches(window)) return new(ExecutionOutcomeKind.Blocked, "目标窗口已关闭。");
        if (task.Window is not null) counter.Increment();
        var hwnd = window.Handle;
        var mode = command.Operation switch
        {
            DesktopOperation.Minimize => 6, // SW_MINIMIZE
            DesktopOperation.Maximize => 3, // SW_MAXIMIZE
            DesktopOperation.Restore => 9, // SW_RESTORE
            _ => IsIconic(hwnd) ? 9 : 0
        };
        token.ThrowIfCancellationRequested();
        if (mode != 0) ShowWindowAsync(hwnd, mode);
        if (command.Operation is DesktopOperation.Open or DesktopOperation.AppendText)
        {
            if (IsIconic(hwnd)) await Task.Delay(60, token);
            await _mouse.WaitAsync(token);
            if (!StillMatches(window)) return new(ExecutionOutcomeKind.Blocked, "目标窗口已关闭。");
            // 刚启动的打包应用（画图/计算器）可能首个窗口已出现但普通 SetForegroundWindow 尚未生效。
            // 统一走线程输入附加+多次置前确认，不再因为一次核验失败把已成功启动的应用报成 Unknown。
            await WindowFocusRetrier.System.EnsureForegroundAsync(hwnd, token);
        }

        for (var attempt = 0; attempt < 15; attempt++)
        {
            await _mouse.WaitAsync(token);
            if (!StillMatches(window)) return new(ExecutionOutcomeKind.Unknown, "目标窗口已变化，未能确认结果。");
            var verified = command.Operation switch
            {
                DesktopOperation.Minimize => IsIconic(hwnd),
                DesktopOperation.Maximize => IsZoomed(hwnd) && !IsIconic(hwnd),
                DesktopOperation.Restore => !IsIconic(hwnd) && !IsZoomed(hwnd),
                _ => GetForegroundWindow() == hwnd && !IsIconic(hwnd)
            };
            if (verified)
            {
                if (command.Operation == DesktopOperation.AppendText)
                {
                    var revision = _mouse.Revision;
                    try
                    {
                        return await Task.Run(() => NotepadInput.Append(window, command.Text!, task.Window is null, token,
                            () => _mouse.RequireUnchanged(revision)), token);
                    }
                    catch (MouseRecheckException) { continue; }
                }
                var message = command.Operation == DesktopOperation.Open
                    ? (task.Window is null ? "已打开 " : "已切换到 ") + command.AppName
                    : "已" + command.Description;
                return new(ExecutionOutcomeKind.Succeeded, message + "。");
            }
            await Task.Delay(70, token);
        }
        return new(ExecutionOutcomeKind.Unknown, $"已请求{command.Description}，未能确认窗口状态。");
    }

    /// <summary>返回桌面上最靠前的非 OurSky 可见应用窗口；用于让画面与 UIA 控件快照来自同一个真实目标。</summary>
    internal static AppWindow? FrontmostSceneWindow()
    {
        AppWindow? found = null;
        EnumWindows((hwnd, _) =>
        {
            if (!IsWindowVisible(hwnd) || IsIconic(hwnd)) return true;
            GetWindowThreadProcessId(hwnd, out var pid);
            if (pid == 0 || pid == (uint)Environment.ProcessId) return true;
            if (DwmGetWindowAttribute(hwnd, 14, out int cloaked, sizeof(int)) == 0 && cloaked != 0) return true;
            var titleBuilder = new StringBuilder(200);
            GetWindowText(hwnd, titleBuilder, titleBuilder.Capacity);
            var title = titleBuilder.ToString();
            if (string.IsNullOrWhiteSpace(title)) return true;
            try
            {
                using var process = Process.GetProcessById((int)pid);
                var path = process.MainModule?.FileName;
                if (string.IsNullOrWhiteSpace(path)) return true;
                found = new AppWindow(hwnd, pid, path, title);
                return false;
            }
            catch (Exception ex) when (ex is Win32Exception or InvalidOperationException or ArgumentException) { return true; }
        }, IntPtr.Zero);
        return found;
    }

    /// <summary>按 Z 序返回当前可见的顶层应用可执行文件（跳过 OurSky 自身），用于识别截图里实际位于前景下方的应用。</summary>
    internal static IReadOnlyList<string> VisibleApplicationPathsByZOrder()
    {
        var paths = new List<string>();
        EnumWindows((hwnd, _) =>
        {
            if (!IsWindowVisible(hwnd) || IsIconic(hwnd)) return true;
            GetWindowThreadProcessId(hwnd, out var pid);
            if (pid == 0 || pid == Environment.ProcessId) return true;
            if (DwmGetWindowAttribute(hwnd, 14, out int cloaked, sizeof(int)) == 0 && cloaked != 0) return true;
            try
            {
                using var process = Process.GetProcessById((int)pid);
                var path = process.MainModule?.FileName;
                if (!string.IsNullOrWhiteSpace(path)) paths.Add(path);
            }
            catch (Exception ex) when (ex is Win32Exception or InvalidOperationException or ArgumentException)
            {
                // 受保护/已退出进程不参与场景应用识别。
            }
            return true;
        }, IntPtr.Zero);
        return paths;
    }

    internal static bool StillMatches(AppWindow window) =>
        IsWindowVisible(window.Handle) && GetWindowThreadProcessId(window.Handle, out var pid) != 0
        && pid == window.ProcessId;

    internal static bool SameDocument(AppWindow window)
    {
        var title = new StringBuilder(180);
        GetWindowText(window.Handle, title, title.Capacity);
        return title.ToString() == window.Title;
    }

    private ExecutionResult Navigate(DesktopTask task, CancellationToken token)
    {
        if (!BrowserNavigation.SafeWebUri(task.Command.Text, out var address))
            return new(ExecutionOutcomeKind.Blocked, "网址无效。");
        var app = task.Command.AppName;
        ProcessStartInfo start;
        if (app == BrowserNavigation.DefaultBrowser)
        {
            start = new ProcessStartInfo(address!.AbsoluteUri) { UseShellExecute = true };
        }
        else
        {
            if (app is not ("Google Chrome" or "Microsoft Edge" or "Firefox") ||
                !InstalledApps.IsValid(app, task.Executable))
                return new(ExecutionOutcomeKind.Blocked, "指定的浏览器不可用。");
            start = new ProcessStartInfo(task.Executable) { UseShellExecute = false };
            RemoveServiceKeys(start);
            start.ArgumentList.Add(address!.AbsoluteUri);
        }
        token.ThrowIfCancellationRequested();
        counter.Increment();
        using var process = Process.Start(start);
        return new(ExecutionOutcomeKind.Succeeded, $"已将 {address!.Host} 交给 {app} 打开。");
    }

    private static string ResolveFolder(string? name)
    {
        var path = name?.Trim() switch
        {
            "桌面" or "桌面文件夹" => Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory),
            "文档" or "我的文档" or "文档文件夹" => Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments),
            "下载" or "下载文件夹" => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Downloads"),
            var input => input
        };
        if (string.IsNullOrWhiteSpace(path) || !Path.IsPathFullyQualified(path) ||
            path.StartsWith(@"\\", StringComparison.Ordinal) ||
            !Directory.Exists(path))
            throw new InvalidOperationException("未找到指定文件夹。请使用完整路径或说“桌面”“文档”“下载”。");
        return Path.GetFullPath(path);
    }

    private static void RemoveServiceKeys(ProcessStartInfo start)
    {
        foreach (var key in start.Environment.Keys.Where(k => k.StartsWith("OURSKY_", StringComparison.OrdinalIgnoreCase)).ToArray())
            start.Environment.Remove(key);
        start.Environment.Remove("DEEPSEEK_API_KEY");
    }

    internal static AppWindow? FindWindow(string appName, IntPtr required = default, string? titleFragment = null)
    {
        AppWindow? found = null;
        EnumWindows((hwnd, _) =>
        {
            if (required != 0 && hwnd != required) return true;
            if (!IsWindowVisible(hwnd) || (required == 0 && (GetWindow(hwnd, 4) != IntPtr.Zero
                || (GetWindowLong(hwnd, -20) & 0x80) != 0))) return true;
            GetWindowThreadProcessId(hwnd, out var pid);
            if (pid == Environment.ProcessId || pid == 0) return true;
            var title = new StringBuilder(180);
            if (GetWindowText(hwnd, title, title.Capacity) == 0 && required == 0) return true;
            if (titleFragment != null && !title.ToString().Contains(titleFragment, StringComparison.OrdinalIgnoreCase)) return true;
            if (DwmGetWindowAttribute(hwnd, 14, out var hidden, sizeof(int)) == 0 && hidden != 0) return true;
            try
            {
                using var host = Process.GetProcessById((int)pid);
                var cls = new StringBuilder(128);
                GetClassName(hwnd, cls, cls.Capacity);
                if (host.ProcessName.Equals("explorer", StringComparison.OrdinalIgnoreCase)
                    && cls.ToString() is not ("CabinetWClass" or "ExploreWClass")
                    && !(required != 0 && GetWindow(hwnd, 4) != IntPtr.Zero)) return true;

                // UWP 应用（如计算器）的可见顶层窗口属于 ApplicationFrameHost，真正应用在它的子窗口中。
                // AppWindow.ProcessId 仍保存顶层宿主 PID 供窗口存活核验；Path 保存实际打包应用路径供控件归属核验。
                Process? packaged = null;
                try
                {
                    var effective = host;
                    if (host.ProcessName.Equals("ApplicationFrameHost", StringComparison.OrdinalIgnoreCase))
                    {
                        packaged = FindPackagedChild(hwnd, pid);
                        if (packaged is null) return true;
                        effective = packaged;
                    }

                    if (appName == "当前窗口")
                    {
                        if (IsIconic(hwnd)) return true;
                    }
                    else if (!InstalledApps.Matches(appName, effective.ProcessName + ".exe")) return true;
                    var path = effective.MainModule?.FileName;
                    if (path is null) return true;
                    found = new(hwnd, pid, path, title.ToString());
                    return false;
                }
                finally
                {
                    packaged?.Dispose();
                }
            }
            catch (Exception ex) when (ex is Win32Exception or InvalidOperationException or ArgumentException)
            {
                return true;
            }
        }, IntPtr.Zero);
        return found;
    }

    private static Process? FindPackagedChild(IntPtr frame, uint hostPid)
    {
        uint childPid = 0;
        EnumChildWindows(frame, (child, _) =>
        {
            GetWindowThreadProcessId(child, out var pid);
            if (pid == 0 || pid == hostPid) return true;
            try
            {
                using var process = Process.GetProcessById((int)pid);
                if (process.ProcessName.Equals("ApplicationFrameHost", StringComparison.OrdinalIgnoreCase)) return true;
                childPid = pid;
                return false;
            }
            catch (Exception ex) when (ex is ArgumentException or InvalidOperationException or Win32Exception)
            {
                return true;
            }
        }, IntPtr.Zero);
        if (childPid == 0) return null;
        try { return Process.GetProcessById((int)childPid); }
        catch (ArgumentException) { return null; }
    }

    /// <summary>稳健恢复并激活任务应用。普通 SetForegroundWindow 在调用方非前台时会被 Windows 拒绝；临时接入前台/目标线程输入队列提高恢复成功率。</summary>
    internal static bool ActivateWindow(IntPtr hwnd)
    {
        if (hwnd == IntPtr.Zero || !IsWindowVisible(hwnd)) return false;
        if (GetForegroundWindow() == hwnd && !IsIconic(hwnd)) return true;
        if (IsIconic(hwnd)) ShowWindowAsync(hwnd, 9);
        var foreground = GetForegroundWindow();
        var foregroundThread = foreground == IntPtr.Zero ? 0 : GetWindowThreadProcessId(foreground, out _);
        var targetThread = GetWindowThreadProcessId(hwnd, out _);
        var currentThread = GetCurrentThreadId();
        var attachedForeground = foregroundThread != 0 && foregroundThread != currentThread
            && AttachThreadInput(currentThread, foregroundThread, true);
        var attachedTarget = targetThread != 0 && targetThread != currentThread
            && AttachThreadInput(currentThread, targetThread, true);
        try
        {
            BringWindowToTop(hwnd);
            ShowWindowAsync(hwnd, 5); // SW_SHOW
            SetForegroundWindow(hwnd);
        }
        finally
        {
            if (attachedTarget) AttachThreadInput(currentThread, targetThread, false);
            if (attachedForeground) AttachThreadInput(currentThread, foregroundThread, false);
        }
        return GetForegroundWindow() == hwnd && !IsIconic(hwnd);
    }

    private delegate bool EnumProc(IntPtr window, IntPtr data);
    [DllImport("user32.dll")] private static extern bool EnumWindows(EnumProc callback, IntPtr data);
    [DllImport("user32.dll")] private static extern bool EnumChildWindows(IntPtr parent, EnumProc callback, IntPtr data);
    [DllImport("user32.dll")] private static extern IntPtr GetWindow(IntPtr window, int command);
    [DllImport("user32.dll")] private static extern int GetWindowLong(IntPtr window, int index);
    [DllImport("user32.dll")] private static extern bool IsWindowVisible(IntPtr window);
    [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(IntPtr window, out uint pid);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern int GetWindowText(IntPtr window, StringBuilder title, int count);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] internal static extern int GetClassName(IntPtr window, StringBuilder name, int count);
    [DllImport("dwmapi.dll")] private static extern int DwmGetWindowAttribute(IntPtr window, int attribute, out int value, int size);
    [DllImport("user32.dll")] private static extern bool SetForegroundWindow(IntPtr window);
    [DllImport("user32.dll")] internal static extern IntPtr GetForegroundWindow();
    [DllImport("user32.dll")] private static extern bool IsIconic(IntPtr window);
    [DllImport("user32.dll")] private static extern bool IsZoomed(IntPtr window);
    [DllImport("user32.dll")] private static extern bool ShowWindowAsync(IntPtr window, int command);
    [DllImport("user32.dll")] private static extern bool AttachThreadInput(uint idAttach, uint idAttachTo, bool attach);
    [DllImport("user32.dll")] private static extern bool BringWindowToTop(IntPtr window);
    [DllImport("kernel32.dll")] private static extern uint GetCurrentThreadId();
}

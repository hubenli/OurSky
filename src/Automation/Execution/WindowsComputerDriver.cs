// P2-B2 过渡：旧 v1 执行链已标 [Obsolete]，本版本保留（一个版本后随旧链删除代码与测试）。届时移除本抑制。
#pragma warning disable CS0618
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Text.RegularExpressions;
using System.Windows.Automation;
using OurSky.Capture;

namespace OurSky.Automation.Execution;

internal sealed class WindowsComputerDriver(IDesktopController desktop, ActionExecutionCounter count, MousePriority? priority = null) : IComputerDriver
{
    private readonly MousePriority _mouse = priority ?? new();

    /// <summary>本地诊断探针可观察绑定的真实控件与派发路径；生产环境保持 null。</summary>
    internal static Action<string>? Trace { get; set; }

    public async Task<bool> PresentAsync(ComputerStep step, bool allowLaunch, CancellationToken token)
    {
        if (step.Kind is "OpenApp" or "OpenUrl" or "SearchWeb" or "OpenFolder") return false;
        var revision = _mouse.Revision;
        var window = await Task.Run(() =>
        {
            var name = InstalledApps.CanonicalName(step.App) ?? step.App.Trim();
            var front = DesktopController.GetForegroundWindow();
            return FindAppWindow(name, front, token) ?? FindAppWindow(name, 0, token);
        }, token).WaitAsync(TimeSpan.FromSeconds(4), token);
        _mouse.RequireUnchanged(revision);
        token.ThrowIfCancellationRequested();
        if (window == null)
        {
            if (!allowLaunch) return false;
            var name = InstalledApps.CanonicalName(step.App) ?? step.App.Trim();
            var launch = await desktop.PrepareAsync(new(DesktopOperation.Open, name), token);
            var executable = Path.GetFileNameWithoutExtension(launch.Executable);
            if (InstalledApps.IsCommandHost(executable)) return false;
            _mouse.RequireUnchanged(revision);
            if (!InstalledApps.Matches(name, Path.GetFileName(launch.Executable)))
                launch = launch with { Command = launch.Command with { AppName = executable } };
            var result = await desktop.ExecuteAsync(launch, token);
            return result.Kind is ExecutionOutcomeKind.Succeeded or ExecutionOutcomeKind.Unknown;
        }
        if (!DesktopController.StillMatches(window) ||
            InstalledApps.IsCommandHost(Path.GetFileNameWithoutExtension(window.Path))) return false;
        if (DesktopController.GetForegroundWindow() == window.Handle && !IsIconic(window.Handle)) return false;
        var activated = DesktopController.ActivateWindow(window.Handle);
        if (!activated)
        {
            await Task.Delay(120, token);
            activated = DesktopController.ActivateWindow(window.Handle);
        }
        await Task.Delay(280, token);
        _mouse.RequireUnchanged(revision);
        Trace?.Invoke($"present app={step.App} hwnd=0x{window.Handle.ToInt64():X} title=[{window.Title}] activated={activated}");
        return activated;
    }

    public async Task<ComputerTarget> BindAsync(ComputerStep step, ComputerDecision position, CaptureFrame frame, CancellationToken token)
    {
        ComputerPolicy.Validate([step]);
        if (step.Kind is "OpenUrl" or "SearchWeb")
        {
            var browser = BrowserNavigation.BrowserName(step.App)
                ?? throw new InvalidOperationException("请明确指定 Chrome、Edge、Firefox 或默认浏览器。");
            var url = step.Kind == "SearchWeb" ? BrowserNavigation.SearchAddress(browser, step.Value!) : step.Value!;
            var task = await desktop.PrepareAsync(new(DesktopOperation.Navigate, browser, url), token);
            return new(step, null, 0, 0, new Uri(url).Host, ComputerPolicy.NeedsConfirmation(step, ""), task);
        }
        if (step.Kind == "OpenFolder")
        {
            var task = await desktop.PrepareAsync(new(DesktopOperation.OpenFolder, "文件资源管理器", step.Value), token);
            return new(step, null, 0, 0, task.Command.Text!, ComputerPolicy.NeedsConfirmation(step, ""), task);
        }
        var name = InstalledApps.CanonicalName(step.App) ?? step.App.Trim();
        if (!InstalledApps.IsProgramName(name) || name == "当前窗口")
            throw new InvalidOperationException("需要明确的桌面应用名称。");
        if (step.Kind == "OpenApp")
        {
            var launch = await desktop.PrepareAsync(new(DesktopOperation.Open, name), token);
            var exe = Path.GetFileNameWithoutExtension(launch.Executable);
            if (InstalledApps.IsCommandHost(exe)) throw new InvalidOperationException("此操作需要你在系统中直接完成。");
            if (!InstalledApps.Matches(name, Path.GetFileName(launch.Executable)))
                launch = launch with { Command = launch.Command with { AppName = exe } };
            return new(step, launch.Window, 0, 0, launch.Executable,
                ComputerPolicy.NeedsConfirmation(step, launch.Executable), launch);
        }

        return await Task.Run(() =>
        {
            int x = 0, y = 0, endX = 0, endY = 0;
            var hasPoint = step.UsesPoint && position.X is >= 0 and <= 1000 && position.Y is >= 0 and <= 1000;
            if (hasPoint)
            {
                x = (int)(frame.Transform.DesktopOriginX + position.X!.Value * frame.PixelWidth / 1000);
                y = (int)(frame.Transform.DesktopOriginY + position.Y!.Value * frame.PixelHeight / 1000);
            }
            var hasDragEnd = step.Kind == "Drag" && position.EndX is >= 0 and <= 1000 && position.EndY is >= 0 and <= 1000;
            if (hasDragEnd)
            {
                endX = (int)(frame.Transform.DesktopOriginX + position.EndX!.Value * frame.PixelWidth / 1000);
                endY = (int)(frame.Transform.DesktopOriginY + position.EndY!.Value * frame.PixelHeight / 1000);
            }
            var point = new Point(x, y);
            var hovered = hasPoint ? GetAncestor(WindowFromPoint(point), 2) : IntPtr.Zero;
            var foreground = DesktopController.GetForegroundWindow();
            var window = (hovered != 0 ? FindAppWindow(name, hovered, token) : null)
                ?? (foreground != 0 ? FindAppWindow(name, foreground, token) : null)
                ?? FindAppWindow(name, 0, token);

            if (window == null || InstalledApps.IsCommandHost(Path.GetFileNameWithoutExtension(window.Path)))
                throw new TargetRecheckException($"尚未找到「{step.App}」的可操作窗口。", obscured: true);

            var focus = GetFocus(window.Handle);
            var namedClick = step.Kind == "Click" ? NamedButton(window, step.Target) : null;
            if (namedClick != null)
            {
                var label = Inspect(namedClick, window);
                Trace?.Invoke($"bind named step={step.Target} control=[{label}] normalized=({position.X},{position.Y}) screen=({x},{y}) window=[{window.Title}]");
                return new ComputerTarget(step, window, x, y, label, ComputerPolicy.NeedsConfirmation(step, label),
                    Focus: focus, ElementId: namedClick.GetRuntimeId());
            }
            if (step.UsesPoint && (!hasPoint || hovered != window.Handle))
                throw new TargetRecheckException(hasPoint
                    ? $"原坐标落在「{step.App}」窗口外，需要重新定位。"
                    : $"尚未定位到「{step.Target}」。", obscured: foreground != window.Handle);
            if (step.Kind == "Drag")
            {
                if (!hasDragEnd) throw new TargetRecheckException($"尚未定位到拖动的终点。", obscured: foreground != window.Handle);
                var endHandle = GetAncestor(WindowFromPoint(new Point(endX, endY)), 2);
                if (endHandle != window.Handle)
                    throw new TargetRecheckException("拖动的终点落在目标窗口外，需要重新定位。", obscured: foreground != window.Handle);
            }
            var control = step.UsesPoint ? InspectPoint(point, window) : "";
            if (step.Kind == "TypeText" && NamedEmptyEdit(window, step.Target) is { } edit)
                control = Inspect(edit, window);
            else if (!step.UsesPoint && DesktopController.GetForegroundWindow() == window.Handle)
                control = InspectFocus(window);
            if (step.UsesPoint)
                Trace?.Invoke($"bind point step={step.Target} normalized=({position.X},{position.Y}→{position.EndX},{position.EndY}) screen=({x},{y}→{endX},{endY}) control=[{control}] window=[{window.Title}]");
            return new ComputerTarget(step, window, x, y, control, ComputerPolicy.NeedsConfirmation(step, control), Focus: focus,
                EndX: endX, EndY: endY);
        }, token).WaitAsync(TimeSpan.FromSeconds(4), token);
    }

    public async Task DispatchAsync(ComputerTarget target, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        var revision = _mouse.Revision;
        _mouse.RequireUnchanged(revision);
        var step = target.Step;
        Trace?.Invoke($"dispatch kind={step.Kind} target={step.Target} control=[{target.Control}] screen=({target.X},{target.Y}) runtimeId={(target.ElementId != null)}");
        if (target.Launch != null)
        {
            var result = await desktop.ExecuteAsync(target.Launch, token);
            if (result.Kind != ExecutionOutcomeKind.Succeeded) throw new InvalidOperationException(result.Message);
            return;
        }
        var window = target.Window!;
        bool Same() => DesktopController.StillMatches(window) && DesktopController.SameDocument(window);
        if (!Same()) throw new TargetRecheckException("窗口内容已切换，需要重新定位。");
        // 优先向具有明确身份的控件发送 UIA 动作，不需要移动鼠标或抢占焦点。
        if (step.Kind is "Click" or "TypeText" && !string.IsNullOrWhiteSpace(target.Control))
        {
            var invoked = await Task.Run(() =>
            {
                if (step.Kind == "Click")
                {
                    var location = new Point(target.X, target.Y);
                    var element = target.ElementId != null ? NamedButton(window, step.Target)
                        : AutomationElement.FromPoint(new System.Windows.Point(target.X, target.Y));
                    if (element == null || Inspect(element, window) != target.Control ||
                        (target.ElementId != null
                            ? !target.ElementId.SequenceEqual(element.GetRuntimeId())
                            : GetAncestor(WindowFromPoint(location), 2) != window.Handle))
                        throw new TargetRecheckException("目标控件已变化，需要重新定位。");
                    if (!AccessibilityObservation.CanActivate(element))
                    {
                        if (target.ElementId != null) throw new TargetRecheckException("控件已不再支持可执行的无障碍动作。");
                        return false;
                    }
                    if (!Same()) throw new TargetRecheckException("目标窗口已变化，需要重新定位。");
                    _mouse.RequireUnchanged(revision);
                    token.ThrowIfCancellationRequested();
                    count.Increment();
                    var actions = string.Join("+", AccessibilityObservation.DescribeActions(element));
                    Trace?.Invoke($"uia activate name=[{target.Control}] actions=[{actions}]: begin");
                    if (!AccessibilityObservation.TryActivate(element)) throw new TargetRecheckException("控件当前无法激活，需要重新定位。");
                    Trace?.Invoke($"uia activate name=[{target.Control}] actions=[{actions}]: returned");
                    return true;
                }
                if (step.Target != target.Control || NamedEmptyEdit(window, target.Control) is not { } edit) return false;
                if (!Same() || Inspect(edit, window) != target.Control) throw new TargetRecheckException("编辑区已变化。");
                var value = (ValuePattern)edit.GetCurrentPattern(ValuePattern.Pattern);
                if (!string.IsNullOrEmpty(value.Current.Value)) throw new InvalidOperationException("目标已有内容，已停止。");
                _mouse.RequireUnchanged(revision);
                token.ThrowIfCancellationRequested();
                count.Increment();
                value.SetValue(step.Value!);
                return true;
            }, token);
            if (invoked) return;
        }
        if (DesktopController.GetForegroundWindow() != window.Handle)
        {
            _mouse.RequireUnchanged(revision);
            token.ThrowIfCancellationRequested();
            if (!DesktopController.ActivateWindow(window.Handle))
            {
                await Task.Delay(100, token);
                DesktopController.ActivateWindow(window.Handle);
            }
            await Task.Delay(180, token);
        }

        bool Active() => Same() && DesktopController.GetForegroundWindow() == window.Handle;
        _mouse.RequireUnchanged(revision);
        if (!Active()) throw new TargetRecheckException($"「{step.App}」未获得前台焦点。", obscured: true);
        if (!step.UsesPoint)
        {
            var focus = GetFocus(window.Handle);
            if (focus == 0 || target.Focus != 0 && target.Focus != focus)
                throw new TargetRecheckException("输入焦点发生变化，需要重新定位。");
            var name = await Task.Run(() => InspectFocus(window), token).WaitAsync(TimeSpan.FromSeconds(3), token);
            _mouse.RequireUnchanged(revision);
            if (!string.IsNullOrEmpty(target.Control) && name != target.Control ||
                !target.Sensitive && ComputerPolicy.NeedsConfirmation(step, name))
                throw new TargetRecheckException("输入目标已改变，需要重新定位并确认。");
            token.ThrowIfCancellationRequested();
            count.Increment();
            await WindowsKeys.SendAsync(step, () => Active() && GetFocus(window.Handle) == focus, _mouse, token);
            return;
        }

        var point = new Point(target.X, target.Y);
        var control = await Task.Run(() => InspectPoint(point, window), token).WaitAsync(TimeSpan.FromSeconds(3), token);
        _mouse.RequireUnchanged(revision);
        var child = WindowFromPoint(point);
        if (!Active() || control != target.Control || GetAncestor(child, 2) != window.Handle)
            throw new TargetRecheckException("控件已变化，需要重新定位。");
        token.ThrowIfCancellationRequested();
        count.Increment();
        // 浏览器页面、WinUI/画图等自绘控件不响应 PostMessage，使用带机器人标记的真实 SendInput 指针事件。
        Trace?.Invoke($"physical mouse kind={step.Kind} screen=({target.X},{target.Y}→{target.EndX},{target.EndY}) control=[{target.Control}]");
        if (step.Kind == "Scroll")
        {
            MouseInjector.Scroll(target.X, target.Y, int.Parse(step.Value!), token);
            return;
        }
        if (step.Kind == "Drag")
        {
            MouseInjector.Drag(target.X, target.Y, target.EndX, target.EndY, token);
            return;
        }

        MouseInjector.Click(target.X, target.Y, step.Kind, token);
        if (step.Kind == "DoubleClick" && revision != _mouse.Revision)
            throw new InvalidOperationException("双击已被打断，第一下可能已生效，未重放。");
    }

    private static string InspectPoint(Point point, AppWindow window)
    {
        var element = AutomationElement.FromPoint(new System.Windows.Point(point.X, point.Y));
        if (element == null) return "";
        LastContext = ContextFor(element, window);
        return Inspect(element, window);
    }

    /// <summary>最近一次 InspectPoint/InspectHit 的上下文：窗口标题 + 指针所在元素最近几级祖先的可访问名称。</summary>
    internal static string LastContext { get; private set; } = "";

    private static string ContextFor(AutomationElement element, AppWindow window)
    {
        var parts = new List<string> { window.Title };
        try
        {
            var walker = TreeWalker.ControlViewWalker;
            var current = element;
            for (var depth = 0; depth < 4 && current is not null; depth++)
            {
                var name = current.Current.Name?.Trim();
                if (!string.IsNullOrWhiteSpace(name) && name.Length <= 120) parts.Add(name);
                if (current.Current.ControlType == ControlType.Window) break;
                current = walker.GetParent(current);
            }
        }
        catch (Exception ex) when (ex is ElementNotAvailableException or InvalidOperationException or System.Runtime.InteropServices.COMException) { }
        return string.Join(" ", parts.Distinct());
    }

    private static AppWindow? FindAppWindow(string name, nint handle, CancellationToken token)
    {
        var result = DesktopController.FindWindow(name, handle);
        if (result != null || InstalledApps.CanonicalName(name) != null) return result;
        var path = InstalledApps.Resolve(name, token);
        return path == null ? null : DesktopController.FindWindow(Path.GetFileNameWithoutExtension(path), handle);
    }

    private static AutomationElement? NamedButton(AppWindow window, string description)
    {
        var names = InvokableNames(description);
        if (names.Count == 0) return null;
        AutomationElement? root;
        try { root = AutomationElement.FromHandle(window.Handle); }
        catch (ElementNotAvailableException) { return null; }

        // 先按可访问名称精确找；随后按真实可见控件名与自然描述的包含关系做无歧义匹配。
        // 这是通用的 UIA 语义绑定，不包含任何应用或图标专用映射。
        foreach (var name in names)
        {
            var exact = root.FindAll(TreeScope.Descendants, new AndCondition(
                new PropertyCondition(AutomationElement.NameProperty, name),
                new PropertyCondition(AutomationElement.IsEnabledProperty, true),
                new PropertyCondition(AutomationElement.IsOffscreenProperty, false)));
            var actionable = exact.Cast<AutomationElement>().Where(AccessibilityObservation.CanActivate).ToList();
            if (actionable.Count == 1) return actionable[0];
            if (actionable.Count > 1)
            {
                var preferred = actionable.Where(e => e.Current.ControlType == ControlType.Button || e.Current.ControlType == ControlType.RadioButton).ToList();
                return preferred.Count == 1 ? preferred[0] : null; // 同名父容器/子按钮并存时只接受明确控件，不猜测
            }
        }

        // 通用字形容错：仅当目标本身是短控件标签，且真实可操作控件中存在唯一一个等长的单字异体（如模型写“撤销”而 UIA 名“撤消”）。
        // 绝不按“描述里包含某个控件名”做子串匹配，也不猜测多个候选；自然画布描述仍按截图坐标派发。
        var all = root.FindAll(TreeScope.Descendants, new AndCondition(
                new PropertyCondition(AutomationElement.IsEnabledProperty, true),
                new PropertyCondition(AutomationElement.IsOffscreenProperty, false)))
            .Cast<AutomationElement>().Where(AccessibilityObservation.CanActivate)
            .Select(e => (Element: e, Name: e.Current.Name.Trim())).ToList();
        var variant = AccessibilityObservation.UniqueOrthographicVariant(names[0], all.Select(x => x.Name));
        if (variant is null) return null;
        var variantMatches = all.Where(x => x.Name == variant).ToList();
        return variantMatches.Count == 1 ? variantMatches[0].Element : null;
    }

    /// <summary>把模型目标描述映射为可能的 UIA 可访问名称；只做无歧义的本地化别名，不按模糊语义乱点。</summary>
    internal static IReadOnlyList<string> InvokableNames(string description)
    {
        var names = new List<string>();
        void Add(string? value)
        {
            var name = value?.Trim();
            if (name is { Length: > 0 and <= 100 } && !names.Contains(name, StringComparer.Ordinal)) names.Add(name);
        }

        var quote = description.IndexOf('「');
        var end = quote < 0 ? -1 : description.IndexOf('」', quote + 1);
        var explicitLabel = end > quote;
        var raw = explicitLabel ? description[(quote + 1)..end].Trim() : description.Trim();
        Add(raw);

        if (!explicitLabel)
        {
            // “保存按钮”“点击发送”等自然描述才剥离常见外壳；引号内的文字保持原样。
            var simplified = Regex.Replace(raw, @"^(?:点击|单击|双击|按下|选择)\s*", "", RegexOptions.CultureInvariant);
            simplified = Regex.Replace(simplified, @"\s*(?:按钮|按键|按钮键|控件|链接)$", "", RegexOptions.CultureInvariant);
            Add(simplified);
        }

        const string digits = "零一二三四五六七八九";
        if (raw.Length == 1 && char.IsAsciiDigit(raw[0]))
        {
            var d = raw[0] - '0';
            Add(d == 0 ? "零" : digits[d].ToString());
            if (d == 0) Add("〇");
        }
        else
        {
            // 仅当描述中只出现一个独立数字时，才把“数字键 3 / 数字按钮 3”映射到单个数字键。
            var digitTokens = Regex.Matches(description, @"(?<![0-9A-Za-z])[0-9](?![0-9A-Za-z])");
            if (digitTokens.Count == 1 && description.IndexOfAny(['+', '-', '*', '/', '=']) < 0)
            {
                var d = digitTokens[0].Value[0] - '0';
                Add(d.ToString());
                Add(d == 0 ? "零" : digits[d].ToString());
            }
        }

        if (raw is "+" || description.Contains("加号", StringComparison.Ordinal) || description.Contains("加键", StringComparison.Ordinal))
        { Add("+"); Add("加"); Add("加号"); }
        if (raw is "-" or "−" || description.Contains("减号", StringComparison.Ordinal) || description.Contains("减键", StringComparison.Ordinal))
        { Add("-"); Add("−"); Add("减"); Add("减号"); }
        if (raw is "*" or "×" || description.Contains("乘号", StringComparison.Ordinal) || description.Contains("乘键", StringComparison.Ordinal) || description.Contains("乘以", StringComparison.Ordinal))
        { Add("×"); Add("乘"); Add("乘号"); }
        if (raw is "/" or "÷" || description.Contains("除号", StringComparison.Ordinal) || description.Contains("除键", StringComparison.Ordinal) || description.Contains("除以", StringComparison.Ordinal))
        { Add("÷"); Add("除"); Add("除号"); }
        if (raw is "=" || description.Contains("等号", StringComparison.Ordinal) || description.Contains("等于", StringComparison.Ordinal))
        { Add("="); Add("等"); Add("等于"); Add("等号"); }
        if (raw is "." or "。" || description.Contains("小数点", StringComparison.Ordinal) || description.Contains("点号", StringComparison.Ordinal))
        { Add("."); Add("小数点"); Add("点"); }
        if (raw is "%" || description.Contains("百分号", StringComparison.Ordinal) || description.Contains("百分比", StringComparison.Ordinal))
        { Add("%"); Add("百分号"); Add("百分比"); }
        if (raw.Equals("C", StringComparison.OrdinalIgnoreCase) || raw.Equals("CE", StringComparison.OrdinalIgnoreCase)
            || description.Contains("清除键", StringComparison.Ordinal) || description.Contains("清除按钮", StringComparison.Ordinal)
            || description.Contains("清空", StringComparison.Ordinal))
        { Add("C"); Add("CE"); Add("清除"); Add("清除按钮"); }
        if (raw.Equals("Backspace", StringComparison.OrdinalIgnoreCase) || description.Contains("退格", StringComparison.Ordinal))
        { Add("Backspace"); Add("退格"); Add("退格键"); }
        return names;
    }

    private static AutomationElement? NamedEmptyEdit(AppWindow window, string name)
    {
        var root = AutomationElement.FromHandle(window.Handle);
        var condition = new AndCondition(new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.Edit),
            new PropertyCondition(AutomationElement.NameProperty, name));
        var matches = root.FindAll(TreeScope.Descendants, condition);
        if (matches.Count != 1) return null;
        var edit = matches[0];
        if (Inspect(edit, window) != name || !edit.TryGetCurrentPattern(ValuePattern.Pattern, out var value)) return null;
        var current = ((ValuePattern)value).Current;
        return !current.IsReadOnly && string.IsNullOrEmpty(current.Value) ? edit : null;
    }

    internal static string InspectFocus(AppWindow window) =>
        Inspect(AutomationElement.FocusedElement ?? throw new InvalidOperationException("无法核对焦点。"), window);

    private static string Inspect(AutomationElement element, AppWindow window)
    {
        var info = element.Current;
        if (info.IsPassword || !info.IsEnabled || info.IsOffscreen)
            throw new InvalidOperationException("目标不可见、不可用或属于密码输入区，请手动处理。");
        if (info.ProcessId != window.ProcessId)
        {
            using var owner = Process.GetProcessById(info.ProcessId);
            if (!string.Equals(owner.MainModule?.FileName, window.Path, StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException("目标控件与授权应用不符。");
        }
        return info.Name?.Trim() ?? "";
    }

    private static void SendMouse(nint hwnd, uint message, nint param, Point point)
    {
        var packed = (point.X & 0xffff) | (point.Y << 16);
        if (!PostMessage(hwnd, message, param, packed)) throw new InvalidOperationException("控件未接受窗口消息。");
    }

    internal static nint GetFocus(nint window)
    {
        var info = new ThreadInfo { Size = Marshal.SizeOf<ThreadInfo>() };
        var thread = GetWindowThreadProcessId(window, out _);
        return thread != 0 && GetGUIThreadInfo(thread, ref info) ? info.Focus : 0;
    }

    /// <summary>点击前的 UIA 命中识别预算；超时即放弃本次输入，避免卡住整轮任务。</summary>
    internal static readonly TimeSpan InspectHitTimeout = TimeSpan.FromMilliseconds(800);

    internal static bool ContainsPoint(AppWindow window, int x, int y)
        => GetAncestor(WindowFromPoint(new Point(x, y)), 2) == window.Handle;

    internal static string InspectHit(AppWindow window, int x, int y)
    {
        var point = new Point(x, y);
        if (!ContainsPoint(window, x, y))
            throw new InvalidOperationException("坐标不在目标窗口内，请先激活目标并重新观察。");
        return InspectPoint(point, window);
    }

    /// <summary>带硬截止的命中识别：底层同步 UIA 可能不响应取消，调用方仍须在预算内拿回控制权。</summary>
    internal static async Task<string> InspectHitAsync(AppWindow window, int x, int y, TimeSpan timeout, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        var probe = Task.Run(() => InspectHit(window, x, y), CancellationToken.None);
        try
        {
            return timeout > TimeSpan.Zero
                ? await probe.WaitAsync(timeout, token).ConfigureAwait(false)
                : await probe.WaitAsync(token).ConfigureAwait(false);
        }
        catch (TimeoutException)
        {
            throw new TimeoutException($"gui_lookup_timeout: 目标识别超过 {timeout.TotalMilliseconds:0} 毫秒，未执行输入，请重新观察。");
        }
    }

    [StructLayout(LayoutKind.Sequential)] private record struct Point(int X, int Y);
    [StructLayout(LayoutKind.Sequential)] private struct ThreadInfo
    {
        public int Size, Flags;
        public nint Active, Focus, Capture, MenuOwner, MoveSize, Caret;
        public int Left, Top, Right, Bottom;
    }
    [DllImport("user32.dll")] private static extern bool GetGUIThreadInfo(uint thread, ref ThreadInfo info);
    [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(nint hwnd, out uint pid);
    [DllImport("user32.dll")] private static extern nint WindowFromPoint(Point point);
    [DllImport("user32.dll")] private static extern nint GetAncestor(nint hwnd, uint flags);
    [DllImport("user32.dll")] private static extern bool SetForegroundWindow(nint hwnd);
    [DllImport("user32.dll")] private static extern bool IsIconic(nint hwnd);
    [DllImport("user32.dll")] private static extern bool ShowWindowAsync(nint hwnd, int command);
    [DllImport("user32.dll")] private static extern bool ScreenToClient(nint hwnd, ref Point point);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern bool PostMessage(nint hwnd, uint msg, nint wParam, nint lParam);
}

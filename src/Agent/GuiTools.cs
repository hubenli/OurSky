using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Text.Json;
using OurSky.Capture;
using OurSky.Automation.Execution;

namespace OurSky.Agent;

internal sealed record GuiWindowInfo(string Title, string Executable, int ProcessId);

internal sealed record GuiSnapshot(GuiWindowInfo Window, IReadOnlyList<AccessibleControl> Controls);

internal sealed record GuiActionResult(bool OK, string Message, bool Unverified = false);

/// <summary>最近一次观察画面的物理坐标帧；click_point/drag/scroll 的 0..1000 坐标都相对它解释。</summary>
internal sealed record GuiCoordinateFrame(
    int PixelWidth, int PixelHeight,
    double DesktopOriginX, double DesktopOriginY,
    double CropOriginX, double CropOriginY,
    double ScaleX, double ScaleY)
{
    public static GuiCoordinateFrame From(CaptureFrame frame) => new(
        frame.PixelWidth, frame.PixelHeight,
        frame.Transform.DesktopOriginX, frame.Transform.DesktopOriginY,
        frame.Transform.CropOriginX, frame.Transform.CropOriginY,
        frame.Transform.ScaleX, frame.Transform.ScaleY);

    public (int X, int Y) MapNormalized(int normalizedX, int normalizedY)
    {
        var sx = ScaleX == 0 ? 1 : ScaleX;
        var sy = ScaleY == 0 ? 1 : ScaleY;
        var imageX = Math.Clamp(normalizedX, 0, 1000) * Math.Max(0, PixelWidth - 1) / 1000d;
        var imageY = Math.Clamp(normalizedY, 0, 1000) * Math.Max(0, PixelHeight - 1) / 1000d;
        return ((int)Math.Round(DesktopOriginX + CropOriginX + imageX / sx),
                (int)Math.Round(DesktopOriginY + CropOriginY + imageY / sy));
    }
}

/// <summary>通用 GUI 后端抽象。生产实现复用 UIA 精确激活、SendInput 键鼠；测试可注入假后端验证参数/风险路径。</summary>
internal interface IGuiBackend
{
    Task<IReadOnlyList<GuiWindowInfo>> ListWindowsAsync(CancellationToken token);
    Task<GuiSnapshot?> GetSnapshotAsync(CancellationToken token);
    Task<GuiActionResult> OpenAppAsync(string app, CancellationToken token);
    Task<GuiActionResult> ClickControlAsync(string name, CancellationToken token);
    Task<GuiActionResult> TypeTextAsync(string text, CancellationToken token);
    Task<GuiActionResult> PressHotkeyAsync(string chord, CancellationToken token);
    Task<GuiActionResult> ClickPointAsync(int normalizedX, int normalizedY, string button, CancellationToken token);
    Task<GuiActionResult> DragAsync(int x1, int y1, int x2, int y2, CancellationToken token);
    Task<GuiActionResult> ScrollAsync(int normalizedX, int normalizedY, int units, CancellationToken token);
}

internal static class GuiToolSet
{
    private static readonly string[] SensitiveLabels =
    [
        "发出", "发送", "发表", "发布", "转发", "提交", "确认", "确定", "同意", "允许", "授权", "共享", "分享", "上传",
        "保存", "另存为", "支付", "购买", "下单", "付款", "转账", "安装", "删除", "清空", "移除", "覆盖", "替换", "丢弃", "退出", "注销",
        "send", "submit", "delete", "remove", "pay", "purchase", "upload", "share", "publish", "save", "confirm", "allow", "authorize", "install"
    ];

    // 名称+上下文：去掉空白/标点后仍命中敏感词，或短命令词出现在敏感上下文中（如“确定”配合“删除/支付”）。
    private static readonly string[] SensitiveContextWords =
    [
        "删除", "清空", "支付", "付款", "转账", "提交", "发送", "发布", "上传", "安装", "卸载", "注销", "退出登录", "格式化", "覆盖"
    ];

    internal static bool IsSensitiveLabel(string label) => IsSensitiveLabel(label, null);

    internal static bool IsSensitiveLabel(string label, string? context)
    {
        if (string.IsNullOrWhiteSpace(label)) return false;
        var normalized = new string(label.Where(c => !char.IsWhiteSpace(c) && !char.IsPunctuation(c)).ToArray());
        if (SensitiveLabels.Any(w => label.Contains(w, StringComparison.OrdinalIgnoreCase)
            || normalized.Contains(w, StringComparison.OrdinalIgnoreCase))) return true;
        return !string.IsNullOrWhiteSpace(context) && normalized.Length <= 6
            && SensitiveContextWords.Any(w => context.Contains(w, StringComparison.OrdinalIgnoreCase));
    }

    internal static bool IsDangerousChord(string chord)
    {
        var tokens = chord.Replace(" ", "").ToUpperInvariant().Split('+');
        return tokens.Any(k => k is "ENTER" or "RETURN" or "DELETE" or "DEL" or "BACKSPACE" or "SPACE" or "S" or "V" or "X" or "W" or "F4" or "Y" or "Z");
    }

    private static string Arg(JsonElement args, string name)
        => args.TryGetProperty(name, out var p) && p.ValueKind == JsonValueKind.String ? p.GetString() ?? "" : "";
    private static int IntArg(JsonElement args, string name, out bool ok)
    {
        ok = args.TryGetProperty(name, out var p) && p.TryGetInt32(out _);
        return ok ? args.GetProperty(name).GetInt32() : 0;
    }

    public static void Register(ToolRegistry registry, IGuiBackend backend)
    {
        registry.Register(ToolSchemas.Define("list_windows", "列出当前桌面可见顶层窗口的标题、可执行文件与进程号。", ToolRisk.ReadOnly), new GuiTool(backend, "list_windows"));
        registry.Register(ToolSchemas.Define("get_ui_snapshot", "读取当前前台（OurSky自身置顶时取其下方可见应用）窗口信息与真实可访问控件列表 name/role/actions/x/y。", ToolRisk.ReadOnly), new GuiTool(backend, "get_ui_snapshot"));
        registry.Register(ToolSchemas.Define("open_app", "通过 Windows 启动或切换到已安装应用（准确应用名，如 画图、记事本、Microsoft Edge、QQ）。", ToolRisk.StateChanging,
            ("app", "string", "已安装应用名称", true)), new GuiTool(backend, "open_app"));
        registry.Register(new ToolDefinition("click_control",
            "按最近 get_ui_snapshot 返回的真实 name 激活唯一控件，可点击、选择、展开或聚焦可编辑输入框。敏感控件名自动需用户确认。",
            ToolRisk.StateChanging,
            ToolSchemas.Object(("name", "string", "最近 get_ui_snapshot 中的真实控件 name", true)),
            call => IsSensitiveLabel(Arg(call.Arguments, "name")) ? ToolRisk.Irreversible : ToolRisk.StateChanging)
            { NeedsObservation = true, ObservationHint = "get_ui_snapshot 或 see_screen" }, new GuiTool(backend, "click_control"));
        registry.Register(ToolSchemas.Define("type_text", "向当前已聚焦输入区键入单行 Unicode 文本（不自动回车）；先点击输入框。", ToolRisk.StateChanging,
            ("text", "string", "要输入的文本，禁止控制字符", true))
            with { NeedsObservation = true, ObservationHint = "get_ui_snapshot 或 see_screen" }, new GuiTool(backend, "type_text"));
        registry.Register(new ToolDefinition("press_hotkey",
            "向当前前台发送组合键，如 Ctrl+A、Ctrl+C、Enter、Tab；危险键/粘贴/保存等自动需用户确认。",
            ToolRisk.StateChanging,
            ToolSchemas.Object(("chord", "string", "组合键，例如 Ctrl+A；允许 Ctrl/Shift/Alt + Tab/Enter/Backspace/F2-F11/方向/字母数字", true)),
            call => IsDangerousChord(Arg(call.Arguments, "chord")) ? ToolRisk.Irreversible : ToolRisk.StateChanging)
            with { NeedsObservation = true, ObservationHint = "get_ui_snapshot 或 see_screen" }, new GuiTool(backend, "press_hotkey"));
        registry.Register(ToolSchemas.Define("click_point", "在最近一次 see_screen/get_ui_snapshot 的观察画面内按归一化坐标(0..1000)点击真实指针，用于无 UIA 语义的画布/自绘控件。窗口截图相对该窗口，主屏截图相对主屏，不要混用两套坐标。", ToolRisk.StateChanging,
            ("x", "integer", "相对最近观察画面的 0..1000 横坐标", true), ("y", "integer", "相对最近观察画面的 0..1000 纵坐标", true), ("button", "string", "left/right/double，默认 left", false))
            with { ClassifyRisk = backend is WindowsGuiBackend windows ? windows.PointRisk : null,
                   NeedsObservation = true, ObservationHint = "get_ui_snapshot 或 see_screen" }, new GuiTool(backend, "click_point"));
        registry.Register(ToolSchemas.Define("drag", "在最近一次观察画面内按归一化坐标按住左键真实拖动，用于画布笔画；起终点 0..1000 与 click_point 同一坐标帧。", ToolRisk.StateChanging,
            ("x1", "integer", "相对最近观察画面的起点横坐标 0..1000", true), ("y1", "integer", "起点纵坐标 0..1000", true), ("x2", "integer", "终点横坐标 0..1000", true), ("y2", "integer", "终点纵坐标 0..1000", true))
            with { NeedsObservation = true, ObservationHint = "get_ui_snapshot 或 see_screen" }, new GuiTool(backend, "drag"));
        registry.Register(ToolSchemas.Define("scroll", "在最近一次观察画面内的归一化位置滚动鼠标滚轮；单位与 click_point 同一坐标帧。units 正数向上、负数向下，绝对值1..12。", ToolRisk.StateChanging,
            ("x", "integer", "相对最近观察画面的横向位置 0..1000", true), ("y", "integer", "相对最近观察画面的纵向位置 0..1000", true), ("units", "integer", "非零滚轮格数，-12..12", true))
            with { NeedsObservation = true, ObservationHint = "get_ui_snapshot 或 see_screen" }, new GuiTool(backend, "scroll"));
    }

    private sealed class GuiTool(IGuiBackend backend, string action) : IToolExecutor
    {
        public async Task<ToolExecution> ExecuteAsync(ToolCall call, CancellationToken token)
        {
            try
            {
                var a = call.Arguments;
                switch (action)
                {
                    case "list_windows":
                    {
                        var windows = await backend.ListWindowsAsync(token).ConfigureAwait(false);
                        return FileToolJson.Ok($"可见顶层窗口 {windows.Count} 个。", new { windows });
                    }
                    case "get_ui_snapshot":
                    {
                        var snap = await backend.GetSnapshotAsync(token).ConfigureAwait(false);
                        if (snap is null) return new ToolExecution(ToolOutcome.Failed, "没有可读取的前台窗口。", Error: "no_foreground_window");
                        return FileToolJson.Ok($"窗口「{snap.Window.Title}」可访问控件 {snap.Controls.Count} 个。", new { window = snap.Window, controls = snap.Controls });
                    }
                    case "open_app":
                    {
                        var app = Arg(a, "app").Trim();
                        if (app.Length is 0 or > 100) return new ToolExecution(ToolOutcome.Failed, "app 参数无效。", Error: "invalid_arguments");
                        var r = await backend.OpenAppAsync(InstalledApps.Normalize(app), token).ConfigureAwait(false);
                        return Action(r);
                    }
                    case "click_control":
                    {
                        var name = Arg(a, "name").Trim();
                        if (name.Length is 0 or > 100) return new ToolExecution(ToolOutcome.Failed, "name 参数无效。", Error: "invalid_arguments");
                        return Action(await backend.ClickControlAsync(name, token).ConfigureAwait(false));
                    }
                    case "type_text":
                    {
                        var text = Arg(a, "text");
                        if (text.Length is 0 or > 4000 || text.Any(char.IsControl)) return new ToolExecution(ToolOutcome.Failed, "text 为空、过长或含控制字符。", Error: "invalid_arguments");
                        return Action(await backend.TypeTextAsync(text, token).ConfigureAwait(false));
                    }
                    case "press_hotkey":
                    {
                        var chord = Arg(a, "chord").Trim();
                        if (chord.Length is 0 or > 40 || !chord.Any(char.IsLetterOrDigit)) return new ToolExecution(ToolOutcome.Failed, "chord 参数无效。", Error: "invalid_arguments");
                        return Action(await backend.PressHotkeyAsync(chord, token).ConfigureAwait(false));
                    }
                    case "click_point":
                    {
                        var x = IntArg(a, "x", out var okx); var y = IntArg(a, "y", out var oky);
                        var button = Arg(a, "button"); if (button.Length == 0) button = "left";
                        if (!okx || !oky || x is < 0 or > 1000 || y is < 0 or > 1000 || button is not ("left" or "right" or "double"))
                            return new ToolExecution(ToolOutcome.Failed, "click_point 坐标或 button 参数无效。", Error: "invalid_arguments");
                        return Action(await backend.ClickPointAsync(x, y, button, token).ConfigureAwait(false));
                    }
                    case "drag":
                    {
                        var x1 = IntArg(a, "x1", out var o1); var y1 = IntArg(a, "y1", out var o2); var x2 = IntArg(a, "x2", out var o3); var y2 = IntArg(a, "y2", out var o4);
                        if (!(o1 && o2 && o3 && o4) || new[] { x1, y1, x2, y2 }.Any(v => v is < 0 or > 1000))
                            return new ToolExecution(ToolOutcome.Failed, "drag 坐标必须是 0..1000 的整数。", Error: "invalid_arguments");
                        return Action(await backend.DragAsync(x1, y1, x2, y2, token).ConfigureAwait(false));
                    }
                    case "scroll":
                    {
                        var x = IntArg(a, "x", out var ox); var y = IntArg(a, "y", out var oy); var u = IntArg(a, "units", out var ou);
                        if (!(ox && oy && ou) || x is < 0 or > 1000 || y is < 0 or > 1000 || u is 0 or < -12 or > 12)
                            return new ToolExecution(ToolOutcome.Failed, "scroll 坐标/units 参数无效。", Error: "invalid_arguments");
                        return Action(await backend.ScrollAsync(x, y, u, token).ConfigureAwait(false));
                    }
                    default: return new ToolExecution(ToolOutcome.Failed, "未知 GUI 动作。", Error: "invalid_action");
                }
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested) { throw; }
            catch (Exception ex) { return new ToolExecution(ToolOutcome.Failed, "GUI 工具失败。", Error: "gui_error: " + ex.Message); }
        }

        private static ToolExecution Action(GuiActionResult r)
            => r.Unverified ? new(ToolOutcome.Unknown, r.Message)
                   : r.OK ? FileToolJson.Ok(r.Message, new { ok = true, message = r.Message })
                   : new ToolExecution(ToolOutcome.Failed, r.Message, Error: "gui_action_failed");
    }
}

/// <summary>生产 GUI 后端：复用既有 Windows 原生实现，不包含应用专用分支。</summary>
internal sealed class WindowsGuiBackend : IGuiBackend
{
    private readonly MousePriority _mouse;
    // 必须复用同一个 _mouse：否则 Paused/Revision 不同步（E-09）。
    private readonly DesktopController _desktop;

    public WindowsGuiBackend(MousePriority? mouse = null)
    {
        _mouse = mouse ?? new();
        _desktop = new DesktopController(new ActionExecutionCounter(), _mouse);
    }

    public Task<IReadOnlyList<GuiWindowInfo>> ListWindowsAsync(CancellationToken token) => Task.Run<IReadOnlyList<GuiWindowInfo>>(() =>
    {
        var list = new List<GuiWindowInfo>();
        foreach (var process in Process.GetProcesses())
        {
            token.ThrowIfCancellationRequested();
            try
            {
                if (process.MainWindowHandle == IntPtr.Zero || string.IsNullOrWhiteSpace(process.MainWindowTitle)) continue;
                var path = "";
                try { path = process.MainModule?.FileName ?? ""; } catch { }
                list.Add(new GuiWindowInfo(process.MainWindowTitle, string.IsNullOrEmpty(path) ? process.ProcessName : Path.GetFileName(path), process.Id));
            }
            catch { }
            finally { process.Dispose(); }
        }
        return list.OrderBy(w => w.Title, StringComparer.OrdinalIgnoreCase).Take(100).ToArray();
    }, token);

    internal static AppWindow? SceneWindow()
    {
        var hwnd = DesktopController.GetForegroundWindow();
        var window = hwnd == 0 ? null : DesktopController.FindWindow("当前窗口", hwnd);
        if (window is null || window.ProcessId == (uint)Environment.ProcessId) window = DesktopController.FrontmostSceneWindow();
        return window;
    }

    private sealed record Observation(AppWindow? Window, int Revision, GuiCoordinateFrame? Frame);
    private volatile Observation? _observed;
    private (int X, int Y, string Label, IntPtr Handle)? _hit;
    private string? _hitFailure;
    internal ToolRisk PointRisk(ToolCall call)
    {
        _hit = null;
        _hitFailure = null;
        var window = _observed?.Window;
        if (window == null || !TryPoint(call.Arguments.GetProperty("x").GetInt32(), call.Arguments.GetProperty("y").GetInt32(), out var x, out var y))
            return ToolRisk.StateChanging;
        string label;
        try
        {
            label = WindowsComputerDriver.InspectHitAsync(window, x, y, WindowsComputerDriver.InspectHitTimeout, CancellationToken.None)
                .GetAwaiter().GetResult();
        }
        catch (Exception ex)
        {
            // 分类阶段拿不到结果时按不可逆处理；执行阶段在目标未核验时不会盲点。
            _hitFailure = ex.Message;
            return ToolRisk.Irreversible;
        }
        _hit = (x, y, label, window.Handle);
        // 名称 + 上下文（窗口标题/控件所在对话框名称）联合判定；短命令词在敏感上下文（删除/支付等）中也需确认。
        var context = window.Title + " " + WindowsComputerDriver.LastContext;
        return GuiToolSet.IsSensitiveLabel(label, context) ? ToolRisk.Irreversible : ToolRisk.StateChanging;
    }
    internal int Revision => _mouse.Revision;
    internal void Observe(AppWindow? window, int revision, CaptureFrame? frame = null)
        => _observed = new(window, revision, frame is null ? null : GuiCoordinateFrame.From(frame));

    internal async Task<AppWindow> TargetAsync(CancellationToken token)
    {
        await _mouse.WaitAsync(token);
        var seen = _observed;
        var current = SceneWindow();
        if (current == null || seen?.Window?.Handle != current.Handle || seen.Window.ProcessId != current.ProcessId ||
            seen.Revision != Revision)
            throw new InvalidOperationException("窗口已切换、鼠标已接管或尚未观察。请重新 get_ui_snapshot 或 see_screen 再定位。");
        // S3-B：隐私规则排除/仅观察的应用不允许派发输入。
        if (!AgentPrivacyPolicy.Active.AllowsInput(current.Path))
            throw new InvalidOperationException("该应用已被隐私规则设为排除或仅观察，不执行输入操作。");
        if (!await WindowFocusRetrier.System.EnsureForegroundAsync(current.Handle, token) || !Valid(current))
            throw new InvalidOperationException("前台目标已变化，请重新观察。");
        return current;
    }

    internal bool Valid(AppWindow target) => !_mouse.Paused && _observed?.Revision == Revision &&
        DesktopController.GetForegroundWindow() == target.Handle && DesktopController.StillMatches(target);

    public Task<GuiSnapshot?> GetSnapshotAsync(CancellationToken token) => Task.Run(() =>
    {
        token.ThrowIfCancellationRequested();
        var revision = Revision;
        var window = SceneWindow();
        if (window is null) return (GuiSnapshot?)null;
        var controls = AccessibilityObservation.Capture(window);
        if (Revision != revision || SceneWindow()?.Handle != window.Handle) return null;
        Observe(window, revision);
        return new GuiSnapshot(new GuiWindowInfo(window.Title, Path.GetFileName(window.Path), (int)window.ProcessId), controls);
    }, token);

    public async Task<GuiActionResult> OpenAppAsync(string app, CancellationToken token)
    {
        var task = await _desktop.PrepareAsync(new DesktopCommand(DesktopOperation.Open, app), token).ConfigureAwait(false);
        var result = await _desktop.ExecuteAsync(task, token).ConfigureAwait(false);
        if (result.Kind == ExecutionOutcomeKind.Succeeded) Observe(DesktopController.FindWindow(task.Command.AppName), Revision);
        return new(result.Kind == ExecutionOutcomeKind.Succeeded, result.Message, result.Kind == ExecutionOutcomeKind.Unknown);
    }

    public Task<GuiActionResult> ClickControlAsync(string name, CancellationToken token) => Task.Run(async () =>
    {
        var window = await TargetAsync(token);
        var ok = AccessibilityObservation.TryActivateNamed(window, name, out var actual, out var message, () =>
        {
            token.ThrowIfCancellationRequested();
            if (!Valid(window)) throw new InvalidOperationException("用户已接管，请重新观察。");
        });
        return ok ? new GuiActionResult(true, $"已激活控件「{actual}」。") : new GuiActionResult(false, message);
    }, token);

    public async Task<GuiActionResult> TypeTextAsync(string text, CancellationToken token)
    {
        var step = new ComputerStep("TypeText", "当前窗口", "", text, false, "文字已输入");
        var target = await TargetAsync(token);
        await SendKeysAsync(step, target, token);
        return new(true, $"已键入 {text.Length} 个字符。");
    }

    public async Task<GuiActionResult> PressHotkeyAsync(string chord, CancellationToken token)
    {
        if (WindowsKeys.Parse(chord) is null) return new(false, "无法识别该组合键。");
        var step = new ComputerStep("Hotkey", "当前窗口", chord, chord, false, "组合键已发送");
        var target = await TargetAsync(token);
        await SendKeysAsync(step, target, token);
        return new(true, $"已发送组合键 {chord}。");
    }

    private Task SendKeysAsync(ComputerStep step, AppWindow target, CancellationToken token)
    {
        var focus = WindowsComputerDriver.GetFocus(target.Handle);
        if (focus == 0) throw new InvalidOperationException("请先聚焦输入目标。");
        WindowsComputerDriver.InspectFocus(target);
        return WindowsKeys.SendAsync(step, () => Valid(target) && WindowsComputerDriver.GetFocus(target.Handle) == focus, _mouse, token);
    }

    private bool TryPoint(int nx, int ny, out int x, out int y)
    {
        var frame = _observed?.Frame ?? new GuiCoordinateFrame(GetSystemMetrics(0), GetSystemMetrics(1), 0, 0, 0, 0, 1, 1);
        (x, y) = frame.MapNormalized(nx, ny);
        var left = GetSystemMetrics(76); var top = GetSystemMetrics(77);
        var w = GetSystemMetrics(78); var h = GetSystemMetrics(79);
        return w > 0 && h > 0 && x >= left && x < left + w && y >= top && y < top + h;
    }

    public Task<GuiActionResult> ClickPointAsync(int normalizedX, int normalizedY, string button, CancellationToken token) => Task.Run(async () =>
    {
        var window = await TargetAsync(token);
        if (!TryPoint(normalizedX, normalizedY, out var x, out var y)) return new GuiActionResult(false, "无法定位观察画面内的目标坐标。");
        var hit = _hit;
        if (hit is not { } cached || cached.X != x || cached.Y != y || cached.Handle != window.Handle)
            return new GuiActionResult(false, _hitFailure ?? "点击目标已改变，请重新观察。");
        if (!WindowsComputerDriver.ContainsPoint(window, x, y))
            return new GuiActionResult(false, "点击目标已改变，请重新观察。");
        MouseInjector.Click(x, y, button == "right" ? "RightClick" : button == "double" ? "DoubleClick" : "Click", token, () => Valid(window));
        return new GuiActionResult(true, $"已在真实指针 ({x},{y}) {button} 点击。");
    }, token);

    public Task<GuiActionResult> DragAsync(int x1, int y1, int x2, int y2, CancellationToken token) => Task.Run(async () =>
    {
        var window = await TargetAsync(token);
        if (!TryPoint(x1, y1, out var sx, out var sy) || !TryPoint(x2, y2, out var ex, out var ey)) return new GuiActionResult(false, "无法定位观察画面内的目标坐标。");
        await WindowsComputerDriver.InspectHitAsync(window, sx, sy, WindowsComputerDriver.InspectHitTimeout, token).ConfigureAwait(false);
        await WindowsComputerDriver.InspectHitAsync(window, ex, ey, WindowsComputerDriver.InspectHitTimeout, token).ConfigureAwait(false);
        MouseInjector.Drag(sx, sy, ex, ey, token, () => Valid(window));
        return new GuiActionResult(true, $"已真实拖动 ({sx},{sy})→({ex},{ey})。");
    }, token);

    public Task<GuiActionResult> ScrollAsync(int normalizedX, int normalizedY, int units, CancellationToken token) => Task.Run(async () =>
    {
        var window = await TargetAsync(token);
        if (!TryPoint(normalizedX, normalizedY, out var x, out var y)) return new GuiActionResult(false, "无法定位观察画面内的目标坐标。");
        await WindowsComputerDriver.InspectHitAsync(window, x, y, WindowsComputerDriver.InspectHitTimeout, token).ConfigureAwait(false);
        MouseInjector.Scroll(x, y, units, token, () => Valid(window));
        return new GuiActionResult(true, $"已在真实指针 ({x},{y}) 滚动 {units} 格。");
    }, token);

    [DllImport("user32.dll")] private static extern int GetSystemMetrics(int index);
}

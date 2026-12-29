using System.IO;
using Microsoft.Extensions.Logging.Abstractions;
using OurSky.Automation.Execution;
using OurSky.Capture;
using OurSky.Vision.DeepSeek;

namespace OurSky.Agent;

/// <summary>模型和本地快指令共用 Windows 启动、定位与核验逻辑。</summary>
internal sealed class DesktopTools(IDesktopController desktop) : IToolExecutor
{
    public void Register(ToolRegistry registry)
    {
        registry.Register(ToolSchemas.Define("open_url", "通过 Windows 在用户指定的真实浏览器打开网址。之后用 get_ui_snapshot 或 see_screen 观察，不要用专用浏览器读它。",
            ToolRisk.StateChanging, ("browser","string","Chrome、Edge、Firefox 或默认浏览器", true), ("url","string","完整 http/https 网址",true))
            with { NeedsObservation = true, ObservationHint = "get_ui_snapshot 或 see_screen" }, this);
        registry.Register(ToolSchemas.Define("open_folder", "在文件资源管理器打开本地文件夹。", ToolRisk.StateChanging,
            ("path","string","绝对路径或桌面、文档、下载",true))
            with { NeedsObservation = true, ObservationHint = "get_ui_snapshot 或 see_screen" }, this);
        registry.Register(ToolSchemas.Define("window_state", "调整指定应用窗口状态。", ToolRisk.StateChanging,
            ("app","string","应用名称",true), ("state","string","maximize/minimize/restore",true)), this);
        registry.Register(ToolSchemas.Define("find_apps", "按关键词在 Windows 开始菜单查找已安装的应用名称，供 open_app 启动。", ToolRisk.ReadOnly,
            ("query","string","应用名或其中一部分",true)), this);
    }

    public async Task<ToolExecution> ExecuteAsync(ToolCall call, CancellationToken token)
    {
        string Arg(string name) => FileToolJson.RequiredString(call.Arguments, name).Trim();
        try
        {
            DesktopCommand command;
            switch (call.Name.ToLowerInvariant())
            {
                case "find_apps":
                    var query = Arg("query");
                    var matches = await Task.Run(() => InstalledApps.Search(query, token), token);
                    return FileToolJson.Ok($"找到 {matches.Length} 个应用。", new { matches });
                case "open_url":
                    var browser = BrowserNavigation.BrowserName(Arg("browser"));
                    if (browser == null) return new(ToolOutcome.Failed, "未识别浏览器，请指定 Chrome、Edge、Firefox 或默认浏览器。");
                    command = new(DesktopOperation.Navigate, browser, Arg("url"));
                    break;
                case "open_folder":
                    command = new(DesktopOperation.OpenFolder, "文件资源管理器", Arg("path"));
                    break;
                case "window_state":
                    var operation = Arg("state") switch
                    {
                        "maximize" => DesktopOperation.Maximize,
                        "minimize" => DesktopOperation.Minimize,
                        "restore" => DesktopOperation.Restore,
                        _ => throw new InvalidOperationException("窗口操作无效。")
                    };
                    command = new(operation, InstalledApps.Normalize(Arg("app")));
                    break;
                default: return new(ToolOutcome.Failed, "未知桌面工具。");
            }
            var task = await desktop.PrepareAsync(command, token);
            var result = await desktop.ExecuteAsync(task, token);
            return new(result.Kind switch
            {
                ExecutionOutcomeKind.Succeeded => ToolOutcome.Succeeded,
                ExecutionOutcomeKind.Unknown => ToolOutcome.Unknown,
                _ => ToolOutcome.Failed
            }, result.Message);
        }
        catch (FileToolException ex) { return FileToolJson.Fail(ex); }
        catch (InvalidOperationException ex) { return new(ToolOutcome.Failed, ex.Message); }
    }
}

/// <summary>单次抓取与实时观察各自管理生命周期，不能为了截图停止当前语音或重置正在执行的任务。</summary>
internal sealed class ScreenTool(IScreenCaptureService live, WindowsGuiBackend gui, FrameHistory? history = null) : IToolExecutor
{
    private readonly SemaphoreSlim _gate = new(1, 1);

    public void Register(ToolRegistry registry) =>
        registry.Register(ToolSchemas.Define("see_screen", "查看当前观察目标（窗口或显示器）的真实截图，定位自绘区域、阅读画面或核验操作结果。截图左上(0,0)、右下(1000,1000)，后续 click_point/drag/scroll 的归一化坐标相对这张图。可用 look_at_screen 切换观察目标。", ToolRisk.ReadOnly), this);

    public async Task<ToolExecution> ExecuteAsync(ToolCall call, CancellationToken token)
    {
        await _gate.WaitAsync(token);
        try
        {
            var source = live.ActiveSource ?? ObservationSourceEnumerator.PrimaryDisplay();
            var lastReason = "capture_timeout";
            for (var attempt = 0; attempt < 2; attempt++)
            {
                token.ThrowIfCancellationRequested();
                var revision = gui.Revision;
                var before = WindowsGuiBackend.SceneWindow();
                CaptureFrame? frame = null;
                // 已有连续视频流时直接复用最新帧（≤160ms），不再每次新建 D3D/WGC 会话；否则再走一次性采集（含 GDI 兜底）。
                if (live.IsCapturing && live.ActiveSource?.Id == source.Id)
                {
                    var latest = live.TryGetLatestFrame();
                    if (latest is not null && DateTimeOffset.UtcNow - latest.CapturedAt < TimeSpan.FromMilliseconds(700))
                        frame = latest;
                    else
                        frame = await WaitNextLiveFrameAsync(TimeSpan.FromMilliseconds(600), token);
                }
                if (frame is null)
                {
                    try
                    {
                        await using var capture = new WgcScreenCaptureService(NullLogger<WgcScreenCaptureService>.Instance);
                        frame = await capture.CaptureOneAsync(source, TimeSpan.FromSeconds(3), token);
                    }
                    catch (OperationCanceledException) { throw; }
                    catch (Exception ex) { lastReason = ex.GetType().Name; }
                }
                token.ThrowIfCancellationRequested();
                if (frame is null) { lastReason = "capture_failed"; continue; }
                if (gui.Revision != revision) { lastReason = "input_changed"; continue; }
                var after = WindowsGuiBackend.SceneWindow();
                var jpeg = DeepSeekComputerPlanner.EncodeScene(frame);
                gui.Observe(after ?? before, revision, frame);
                history?.Ingest(frame);
                return FileToolJson.Ok($"已获取「{source.DisplayName}」画面。", new { frame.PixelWidth, frame.PixelHeight, source = source.DisplayName, sourceId = source.Id.Value, title = (after ?? before)?.Title, windowId = (after ?? before)?.Handle.ToInt64() })
                    with { Jpeg = jpeg };
            }
            return new(ToolOutcome.Failed, "未取得稳定画面，请重新观察或使用 get_ui_snapshot。", Error: "screen_capture_failed: " + lastReason);
        }
        finally { _gate.Release(); }
    }

    private async Task<CaptureFrame?> WaitNextLiveFrameAsync(TimeSpan timeout, CancellationToken token)
    {
        var tcs = new TaskCompletionSource<CaptureFrame>(TaskCreationOptions.RunContinuationsAsynchronously);
        void Handler(object? sender, CaptureFrame frame) => tcs.TrySetResult(frame);
        live.FrameArrived += Handler;
        try
        {
            using var cts = CancellationTokenSource.CreateLinkedTokenSource(token);
            cts.CancelAfter(timeout);
            using var reg = cts.Token.Register(() => tcs.TrySetCanceled(cts.Token));
            return await tcs.Task.ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (!token.IsCancellationRequested)
        {
            return live.TryGetLatestFrame();
        }
        finally { live.FrameArrived -= Handler; }
    }
}

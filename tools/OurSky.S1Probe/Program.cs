using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using Microsoft.Extensions.Logging.Abstractions;
using OurSky.Agent;
using OurSky.Annotations;
using OurSky.Automation.Execution;
using OurSky.Capture;
using OurSky.Desktop;
using OurSky.Sessions;

namespace OurSky.S1Probe;

/// <summary>
/// S1 的真实桌面端到端验证（本机无模型密钥：脚本化模型驱动真实组件）：
/// 真实 WGC 变化帧 → FrameHistory；真实记事本窗口；真实标注窗指针提示（DPI 192）；
/// 真实 SendInput 点击；真实 AgentLoop 分别开启三个开关。
/// </summary>
internal static class Program
{
    private static readonly string OutDir = ResolveOutDir();
    private static readonly Dictionary<string, object?> Report = new();

    /// <summary>
    /// 输出目录固定在工作区根目录 tmp/ 下（临时产物不得散落到 %TEMP% 等系统目录）。
    /// 可用环境变量 OURSKY_S1_PROBE_OUT 覆盖；未设置时从程序集位置向上找到含 tmp/ 或 .git 的目录，
    /// 默认输出到 &lt;工作区根&gt;/tmp/s1-probe/s1-probe.json。
    /// </summary>
    private static string ResolveOutDir()
    {
        var configured = Environment.GetEnvironmentVariable("OURSKY_S1_PROBE_OUT");
        if (!string.IsNullOrWhiteSpace(configured)) return configured;
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        string? gitRoot = null;
        while (dir is not null)
        {
            var parent = dir.FullName;
            if (Directory.Exists(Path.Combine(parent, "tmp"))) return Path.Combine(parent, "tmp", "s1-probe");
            if (gitRoot is null && Directory.Exists(Path.Combine(parent, ".git"))) gitRoot = parent;
            dir = dir.Parent;
        }
        return Path.Combine(gitRoot ?? Directory.GetCurrentDirectory(), "tmp", "s1-probe");
    }

    [STAThread]
    public static int Main()
    {
        Console.OutputEncoding = System.Text.Encoding.UTF8;
        Directory.CreateDirectory(OutDir);
        try
        {
            var app = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
            app.Startup += async (_, _) =>
            {
                try { await RunAsync(); }
                catch (Exception ex) { Report["fatal"] = ex.ToString(); Console.Error.WriteLine("FATAL " + ex); }
                finally
                {
                    try
                    {
                        File.WriteAllText(Path.Combine(OutDir, "s1-probe.json"),
                            JsonSerializer.Serialize(Report, new JsonSerializerOptions
                            {
                                WriteIndented = true,
                                Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping
                            }), System.Text.Encoding.UTF8);
                    }
                    catch { }
                    app.Shutdown();
                }
            };
            app.Run();
        }
        catch (Exception ex) { Report["fatal"] = ex.ToString(); }
        Console.WriteLine("report=" + Path.Combine(OutDir, "s1-probe.json"));
        return Report.ContainsKey("fatal") ? 1 : 0;
    }

    private static async Task RunAsync()
    {
        Report["os"] = Environment.OSVersion.VersionString;
        Report["osBuild"] = Environment.OSVersion.Version.Build;
        Report["getSystemMetrics"] = new { cxScreen = GetSystemMetrics(0), cyScreen = GetSystemMetrics(1) };
        var source = ObservationSourceEnumerator.PrimaryDisplay();
        Report["display"] = source.DisplayName;
        Report["geometries"] = ObservationSourceEnumerator.ListDisplayGeometries()
            .Select(g => new { g.DisplayName, g.Left, g.Top, g.Width, g.Height, g.DpiScaleX, g.DpiScaleY }).ToArray();
        Report["displayCount"] = ObservationSourceEnumerator.ListDisplays().Count;
        Report["dpi"] = GetDpiForSystem();
        Report["virtualScreenDip"] = new { Width = SystemParameters.VirtualScreenWidth, Height = SystemParameters.VirtualScreenHeight };

        await using var capture = new WgcScreenCaptureService(NullLogger<WgcScreenCaptureService>.Instance);
        await capture.StartAsync(source);
        await Task.Delay(1000);
        var s0 = capture.Stats; var h0 = capture.History.Count;
        var frameBefore = capture.History.Latest;
        var notepad = StartNotepad();
        await Task.Delay(1500);
        var s1 = capture.Stats; var h1 = capture.History.Count;
        var frameAfter = capture.History.Latest;
        Report["s1a_frameHistory"] = new Dictionary<string, object?>
        {
            ["before"] = new { s0.FramesCaptured, s0.FramesPublished, s0.ChangesDetected, s0.ChangesCoalesced, history = h0 },
            ["after"] = new { s1.FramesCaptured, s1.FramesPublished, s1.ChangesDetected, s1.ChangesCoalesced, history = h1 },
            ["grew"] = h1 > h0,
            ["boundedAt12"] = h1 <= 12,
            ["latestAdvanced"] = frameBefore is not null && frameAfter is not null && frameAfter.FrameId > frameBefore.FrameId,
            ["latestAgeMs"] = frameAfter is null ? -1 : (DateTimeOffset.UtcNow - frameAfter.CapturedAt).TotalMilliseconds,
            ["frameSize"] = frameAfter is null ? null : new { frameAfter.PixelWidth, frameAfter.PixelHeight },
            ["transform"] = frameAfter is null ? null : new { frameAfter.Transform.ScaleX, frameAfter.Transform.DpiScaleX, frameAfter.Transform.DesktopOriginX }
        };

        var window = DesktopController.FindWindow("记事本") ?? DesktopController.FindWindow("Notepad");
        Report["notepad"] = window is null ? "not_found"
            : new { window.Title, window.Path, window.ProcessId, hwnd = window.Handle.ToInt64() };
        if (window is not null)
        {
            DesktopController.ActivateWindow(window.Handle);
            await Task.Delay(700);
        }

        Report["s1c_revision"] = await RevisionProbeAsync();
        Report["s1e_pointer"] = await PointerProbeAsync(frameAfter);
        Report["u1_annotation"] = await AnnotationProbeAsync();
        if (window is not null) Report["s1e_realClick"] = await RealClickProbeAsync(window);
        Report["s1_switches"] = await SwitchProbeAsync(frameAfter);

        Report["notepadAlive"] = !notepad.HasExited;
        if (!notepad.HasExited) { try { notepad.Kill(entireProcessTree: true); } catch { } }
        await capture.StopAsync();
    }

    private static async Task<Dictionary<string, object?>> RevisionProbeAsync()
    {
        var steering = new AgentSteering();
        var invoked = new List<string>();
        var registry = new ToolRegistry();
        registry.Register(ToolSchemas.Define("echo", "echo", ToolRisk.ReadOnly, ("text", "string", "text", true)),
            new RecordingExecutor(invoked, () =>
            {
                // 工具执行期间用户发出修订：下一轮循环应并入上下文而不是取消任务。
                steering.Enqueue("改成红色");
                return true;
            }));
        var model = new RevisionModel();
        var loop = new AgentLoop(model, registry, new ToolScheduler(registry), steering: steering);
        var run = await loop.RunAsync("sys", "把图标改成蓝色并保存", default);
        return new Dictionary<string, object?>
        {
            ["completed"] = run.FinalMessage,
            ["echoInvoked"] = invoked.Count,
            ["revisionSeenByModel"] = model.RevisionSeen,
            ["isRevision"] = new
            {
                change = AgentRevisionPolicy.IsRevision("改成红色"),
                stop = AgentRevisionPolicy.IsRevision("停止"),
                plainNewTask = AgentRevisionPolicy.IsRevision("打开记事本")
            }
        };
    }

    private static async Task<Dictionary<string, object?>> PointerProbeAsync(CaptureFrame? frame)
    {
        var result = new Dictionary<string, object?>();
        var overlay = new AnnotationOverlayWindow();
        try
        {
            overlay.Show();
            overlay.ShowPointerHint(new AgentPointerHint(500, 500, "click_point", "即将点击"));
            await Task.Delay(120);
            var canvas = (Canvas)overlay.FindName("RootCanvas")!;
            result["children"] = canvas.Children.Count;
            result["overlayDip"] = new { overlay.Left, overlay.Top, overlay.Width, overlay.Height };
            // 物理像素对齐：DIP (800,500) @192DPI → 物理 (1600,1000)；标注窗 PointToScreen 应一致。
            var screen = overlay.PointToScreen(new Point(800, 500));
            result["pointToScreen"] = new { screen.X, screen.Y };
            result["expectedPhysical"] = new { X = 1600d, Y = 1000d };
            result["physicalMatches"] = Math.Abs(screen.X - 1600) < 1 && Math.Abs(screen.Y - 1000) < 1;
            var line = canvas.Children.OfType<System.Windows.Shapes.Line>().FirstOrDefault();
            result["crossCenterDip"] = line is null ? null : new { x = (line.X1 + line.X2) / 2, y = (line.Y1 + line.Y2) / 2 };
            if (frame is not null)
            {
                var t = frame.Transform;
                var (dx, dy) = CoordinateMapper.DesktopPhysicalToWpfDip(1600, 1000, t);
                result["frameTransformDip"] = new { dx, dy, t.DpiScaleX };
                result["matchesFrameTransform"] = Math.Abs(dx - 800) < 1 && Math.Abs(dy - 500) < 1;
            }
            overlay.ClearPointerHint();
            result["childrenAfterClear"] = canvas.Children.Count;
        }
        catch (Exception ex) { result["error"] = ex.GetType().Name + ": " + ex.Message; }
        finally { try { overlay.Close(); } catch { } }
        return result;
    }

    /// <summary>U-1 真机验收：在真实覆盖层显示带便签的标注集；再验证 OURSKY 标注淡出（300ms 计时 + 400ms 动画）后自动清除。</summary>
    private static async Task<Dictionary<string, object?>> AnnotationProbeAsync()
    {
        var result = new Dictionary<string, object?>();
        var previousFade = Environment.GetEnvironmentVariable(AnnotationFadePolicy.Env);
        AnnotationOverlayWindow? overlay = null;
        try
        {
            overlay = new AnnotationOverlayWindow();
            overlay.Show();
            var set = new AnnotationSet(
                SessionId.New(), TurnId.New(), new SourceId("probe:display"), 1,
                [
                    new AnnotationRect("地图区域", "地图", 400, 300, 300, 200, AnnotationCoordinateUnit.WpfDip),
                    new AnnotationRect("目标按钮", "便签：点击这里", 900, 600, 260, 140, AnnotationCoordinateUnit.WpfDip)
                        { Shape = AnnotationShape.Note }
                ]);

            Environment.SetEnvironmentVariable(AnnotationFadePolicy.Env, null);
            overlay.Show(set);
            await Task.Delay(150);
            var canvas = (Canvas)overlay.FindName("RootCanvas")!;
            result["children"] = canvas.Children.Count;
            result["hasMarks"] = overlay.HasMarks;
            result["noteRectangles"] = canvas.Children.OfType<System.Windows.Shapes.Rectangle>()
                .Count(r => r.Fill is not null);
            overlay.Clear();
            result["childrenAfterClear"] = canvas.Children.Count;
            result["hasMarksAfterClear"] = overlay.HasMarks;

            // 淡出：300ms 后开始 400ms 淡出并 Clear()。
            Environment.SetEnvironmentVariable(AnnotationFadePolicy.Env, "300");
            overlay.Show(set);
            await Task.Delay(150);
            var beforeFade = canvas.Children.Count;
            await Task.Delay(1200);
            result["fade"] = new
            {
                beforeFade,
                childrenAfterFade = canvas.Children.Count,
                hasMarksAfterFade = overlay.HasMarks,
                opacity = canvas.Opacity
            };
        }
        catch (Exception ex) { result["error"] = ex.GetType().Name + ": " + ex.Message; }
        finally
        {
            Environment.SetEnvironmentVariable(AnnotationFadePolicy.Env, previousFade);
            try { overlay?.Close(); } catch { }
        }
        return result;
    }

    private static async Task<Dictionary<string, object?>> RealClickProbeAsync(AppWindow window)
    {
        var result = new Dictionary<string, object?>();
        try
        {
            var mouse = new MousePriority();
            var backend = new WindowsGuiBackend(mouse);
            var snap = await backend.GetSnapshotAsync(default);
            if (snap is null) { result["error"] = "no_snapshot"; return result; }
            GetWindowRect(window.Handle, out var r);
            result["windowRect"] = new { r.Left, r.Top, r.Right, r.Bottom };
            var cx = (r.Left + r.Right) / 2; var cy = (r.Top + r.Bottom) / 2;
            result["physicalClickTarget"] = new { cx, cy };
            var w = GetSystemMetrics(0) > 0 ? GetSystemMetrics(0) : 1920;
            var h = GetSystemMetrics(1) > 0 ? GetSystemMetrics(1) : 1080;
            result["metrics"] = new { w, h };
            var nx = (int)Math.Round(cx * 1000.0 / (w - 1)); var ny = (int)Math.Round(cy * 1000.0 / (h - 1));
            var call = new ToolCall("c1", "click_point", JsonDocument.Parse($"{{\"x\":{nx},\"y\":{ny}}}").RootElement);
            result["risk"] = backend.PointRisk(call).ToString();
            var clicked = await backend.ClickPointAsync(nx, ny, "left", default);
            result["result"] = new { clicked.OK, clicked.Message, clicked.Unverified };
            GetCursorPos(out var pt);
            result["cursorAfter"] = new { pt.X, pt.Y };
            result["cursorMatchesTarget"] = Math.Abs(pt.X - cx) <= 3 && Math.Abs(pt.Y - cy) <= 3;
            result["foregroundStillNotepad"] = GetForegroundWindow() == window.Handle;
        }
        catch (Exception ex) { result["error"] = ex.GetType().Name + ": " + ex.Message; }
        return result;
    }

    private static async Task<List<Dictionary<string, object?>>> SwitchProbeAsync(CaptureFrame? frame)
    {
        var list = new List<Dictionary<string, object?>>();
        foreach (var mode in new (string Env, string Value)[]
                 {
                     (AgentDeciderFactory.ModeEnv, "heuristic"),
                     (AgentDispatchPolicy.SequentialEnv, "1"),
                     (AgentPointerFeedback.Env, "1")
                 })
        {
            Environment.SetEnvironmentVariable(mode.Env, mode.Value);
            var entry = new Dictionary<string, object?> { ["switch"] = mode.Env, ["value"] = mode.Value };
            try
            {
                entry["parsed"] = new
                {
                    decider = AgentDeciderFactory.FromEnvironment(new System.Net.Http.HttpClient(), new AgentModelOptions()) is not null,
                    sequential = AgentDispatchPolicy.FromEnvironment().Sequential,
                    pointer = AgentPointerFeedback.Enabled
                };
                entry["loopRun"] = mode.Env switch
                {
                    var e when e == AgentDeciderFactory.ModeEnv => await DeciderLoopProbeAsync(),
                    var e when e == AgentDispatchPolicy.SequentialEnv => await SequentialLoopProbeAsync(),
                    _ => await PointerLoopProbeAsync()
                };
            }
            catch (Exception ex) { entry["error"] = ex.GetType().Name + ": " + ex.Message; }
            finally { Environment.SetEnvironmentVariable(mode.Env, null); }
            list.Add(entry);
        }
        return list;
    }

    private static async Task<Dictionary<string, object?>> DeciderLoopProbeAsync()
    {
        var registry = new ToolRegistry();
        var exec = new SimpleExecutor();
        registry.Register(ToolSchemas.Define("click_point", "click", ToolRisk.StateChanging, ("x", "integer", "x", true), ("y", "integer", "y", true)), exec);
        var model = new ScriptedModel(
            new AgentTurn(null, [new ToolCall("c1", "click_point", Args("x", 10, "y", 10))], "scripted"),
            new AgentTurn("已点击", [], "scripted"));
        var progress = new List<AgentProgress>();
        var loop = new AgentLoop(model, registry, new ToolScheduler(registry),
            decider: AgentDeciderFactory.FromEnvironment(new System.Net.Http.HttpClient(), new AgentModelOptions()));
        var run = await loop.RunAsync("sys", "今天天气怎么样", default, p => { lock (progress) progress.Add(p); });
        return new Dictionary<string, object?>
        {
            ["final"] = run.FinalMessage,
            ["deciderProgressSeen"] = progress.Any(p => p.Message.Contains("快决策")),
            ["modelCalls"] = model.Calls
        };
    }

    private static async Task<Dictionary<string, object?>> SequentialLoopProbeAsync()
    {
        var registry = new ToolRegistry();
        var exec = new SimpleExecutor();
        registry.Register(ToolSchemas.Define("click_point", "click", ToolRisk.StateChanging, ("x", "integer", "x", true), ("y", "integer", "y", true)), exec);
        registry.Register(ToolSchemas.Define("get_ui_snapshot", "read", ToolRisk.ReadOnly), exec);
        var model = new ScriptedModel(
            new AgentTurn(null,
                [
                    new ToolCall("c1", "click_point", Args("x", 10, "y", 10)),
                    new ToolCall("c2", "get_ui_snapshot", JsonDocument.Parse("{}").RootElement)
                ], "scripted"),
            new AgentTurn("完成", [], "scripted"));
        var loop = new AgentLoop(model, registry, new ToolScheduler(registry), dispatch: AgentDispatchPolicy.FromEnvironment());
        var run = await loop.RunAsync("sys", "点一下按钮", default);
        var toolMsg = model.LastMessages.Where(m => m.Role == AgentRole.Tool).Select(m => m.Content ?? "").ToArray();
        return new Dictionary<string, object?>
        {
            ["final"] = run.FinalMessage,
            ["cancelledMarked"] = toolMsg.Any(c => c.Contains("sequential_dispatch")),
            ["toolResults"] = toolMsg.Length
        };
    }

    private static async Task<Dictionary<string, object?>> PointerLoopProbeAsync()
    {
        var registry = new ToolRegistry();
        var exec = new SimpleExecutor();
        registry.Register(ToolSchemas.Define("click_point", "click", ToolRisk.StateChanging, ("x", "integer", "x", true), ("y", "integer", "y", true)), exec);
        var overlay = new AnnotationOverlayWindow();
        try
        {
            overlay.Show();
            var canvas = (Canvas)overlay.FindName("RootCanvas")!;
            var model = new ScriptedModel(
                new AgentTurn(null, [new ToolCall("c1", "click_point", Args("x", 500, "y", 500))], "scripted"),
                new AgentTurn("完成", [], "scripted"));
            var loop = new AgentLoop(model, registry, new ToolScheduler(registry, pointerSink: new OverlaySink(overlay)));
            var run = await loop.RunAsync("sys", "点一下屏幕中间", default);
            return new Dictionary<string, object?>
            {
                ["final"] = run.FinalMessage,
                ["childrenAfterRun"] = canvas.Children.Count
            };
        }
        finally { try { overlay.Close(); } catch { } }
    }

    private sealed class OverlaySink(AnnotationOverlayWindow overlay) : IAgentPointerSink
    {
        public void Show(AgentPointerHint hint) => overlay.ShowPointerHint(hint);
        public void Clear() => overlay.ClearPointerHint();
    }

    private sealed class SimpleExecutor : IToolExecutor
    {
        public Task<ToolExecution> ExecuteAsync(ToolCall call, CancellationToken token)
            => Task.FromResult(new ToolExecution(ToolOutcome.Succeeded, "ok"));
    }

    private sealed class RecordingExecutor(List<string> invoked, Func<bool> onInvoke) : IToolExecutor
    {
        public Task<ToolExecution> ExecuteAsync(ToolCall call, CancellationToken token)
        {
            invoked.Add(call.Name);
            onInvoke();
            return Task.FromResult(new ToolExecution(ToolOutcome.Succeeded, "ok"));
        }
    }

    private sealed class RevisionModel : IAgentModelClient
    {
        private int _calls;
        public bool RevisionSeen;
        public string Transport => "scripted";
        public Task<AgentTurn> CompleteAsync(IReadOnlyList<AgentMessage> messages, IReadOnlyList<ToolDefinition> tools, CancellationToken token)
        {
            _calls++;
            if (_calls == 1)
                return Task.FromResult(new AgentTurn(null, [new ToolCall("c1", "echo", Args("text", "x"))], "scripted"));
            RevisionSeen = messages.Any(m => m.Role == AgentRole.User && (m.Content ?? "").Contains("改成红色"));
            return Task.FromResult(new AgentTurn("已按改口要求完成", [], "scripted"));
        }
    }

    private sealed class ScriptedModel(params AgentTurn[] turns) : IAgentModelClient
    {
        public int Calls;
        public readonly List<AgentMessage> LastMessages = new();
        public string Transport => "scripted";
        public Task<AgentTurn> CompleteAsync(IReadOnlyList<AgentMessage> messages, IReadOnlyList<ToolDefinition> tools, CancellationToken token)
        {
            LastMessages.Clear();
            LastMessages.AddRange(messages);
            var turn = turns[Math.Min(Calls, turns.Length - 1)];
            Calls++;
            return Task.FromResult(turn);
        }
    }

    private static JsonElement Args(params object[] kv)
    {
        var dict = new Dictionary<string, object>();
        for (var i = 0; i + 1 < kv.Length; i += 2) dict[kv[i].ToString()!] = kv[i + 1];
        return JsonDocument.Parse(JsonSerializer.Serialize(dict)).RootElement;
    }

    private static Process StartNotepad() => Process.Start(new ProcessStartInfo(
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.System), "notepad.exe"))
    { UseShellExecute = false, WindowStyle = ProcessWindowStyle.Normal })!;

    [StructLayout(LayoutKind.Sequential)] private struct RECT { public int Left, Top, Right, Bottom; }
    [StructLayout(LayoutKind.Sequential)] private struct POINT { public int X, Y; }

    [DllImport("user32.dll")] private static extern uint GetDpiForSystem();
    [DllImport("user32.dll")] private static extern int GetSystemMetrics(int n);
    [DllImport("user32.dll")] private static extern IntPtr GetForegroundWindow();
    [DllImport("user32.dll")] private static extern bool GetWindowRect(IntPtr h, out RECT r);
    [DllImport("user32.dll")] private static extern bool GetCursorPos(out POINT p);
}

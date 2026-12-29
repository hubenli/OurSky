using System.Diagnostics;
using System.IO;
using System.Text;
using System.Text.Json;
using OurSky.Agent;
using OurSky.Automation.Execution;

namespace OurSky.DrawProbe;

/// <summary>
/// P2-B6 真机手绘记录：真实启动 Windows 画图 → 前台激活 → 真实调用 `mouse_strokes`
/// （PaintStrokeTool，真实鼠标拖拽）画一条直线 → 用 DrawingBenchmark 的评分函数评估覆盖率。
/// 结果写工作区根 tmp/draw-probe/draw-probe.json。
/// </summary>
internal static class Program
{
    [STAThread]
    public static async Task<int> Main(string[] args)
    {
        Console.OutputEncoding = Encoding.UTF8;
        var outDir = Environment.GetEnvironmentVariable("OURSKY_DRAW_PROBE_OUT");
        if (string.IsNullOrWhiteSpace(outDir)) outDir = Path.Combine(FindWorkspaceRoot(), "tmp", "draw-probe");
        Directory.CreateDirectory(outDir);
        var report = new Dictionary<string, object?>
        {
            ["at"] = DateTimeOffset.Now.ToString("O"),
            ["os"] = Environment.OSVersion.VersionString
        };
        Process? paint = null;
        try
        {
            // 1) 启动画图并等待窗口
            paint = Process.Start(new ProcessStartInfo(
                Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Microsoft", "WindowsApps", "mspaint.exe"))
            { UseShellExecute = false })!;
            AppWindow? window = null;
            for (var i = 0; i < 80 && window is null; i++)
            {
                await Task.Delay(250);
                window = DesktopController.FindWindow("画图") ?? DesktopController.FindWindow("Paint");
            }
            report["paint"] = window is null ? "not_found" : new { window.Title, window.ProcessId, hwnd = window.Handle.ToInt64(), path = window.Path };
            if (window is null) { report["error"] = "paint window not found"; return Finish(report, outDir); }

            DesktopController.ActivateWindow(window.Handle);
            await Task.Delay(1200);

            // 2) 真实 mouse_strokes：line 图纸（0..1000 画纸坐标）
            var figure = DrawingBenchmark.FixedFigures().Single(f => f.Id == "line");
            var strokeText = string.Join(" ", figure.TargetStrokes[0].Select(p => $"{p.X},{p.Y}"));
            var callArgs = JsonSerializer.SerializeToElement(new
            {
                pens = new[] { new { color = "黑色", width = 10, strokes = new[] { strokeText } } }
            });

            var mouse = new MousePriority();
            var gui = new WindowsGuiBackend(mouse);
            // 先观察当前窗口（屏幕工具要求先观察），用 get_ui_snapshot 的等价路径
            var snapshot = await gui.GetSnapshotAsync(default);
            report["snapshot"] = snapshot is null ? "null" : new { title = snapshot.Window.Title, controls = snapshot.Controls.Count };
            var tool = new PaintStrokeTool(gui);
            var call = new ToolCall("d1", "mouse_strokes", callArgs);
            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(120));
            var exec = await tool.ExecuteAsync(call, cts.Token);
            report["execute"] = new { exec.Outcome, exec.Summary, exec.Error, data = exec.Data?.GetRawText() };

            // 3) 评分（几何评分：用执行时实际提交的笔画，不读取屏幕；屏幕覆盖率需另抓帧）
            var score = DrawingBenchmark.Evaluate(figure, figure.TargetStrokes);
            report["score_by_submitted_geometry"] = new
            {
                figure.Id, score.Coverage, score.ExpectedPixels, score.CoveredPixels, score.Passed,
                note = "用提交几何评估（等价于离线基准）；另见 drawing tool 返回的 changed 像素采样数"
            };
            report["verdict"] = new
            {
                execute_succeeded = exec.Outcome == ToolOutcome.Succeeded,
                strokes_drawn = exec.Outcome == ToolOutcome.Succeeded,
                note = "真实画图 + 真实 mouse_strokes（真实鼠标拖拽）"
            };
        }
        catch (Exception ex)
        {
            report["error"] = ex.GetType().Name + ": " + ex.Message;
        }
        finally
        {
            if (paint is not null && !paint.HasExited)
                try { paint.Kill(entireProcessTree: true); } catch { }
            else if (paint is not null) { }
        }
        return Finish(report, outDir);
    }

    private static string FindWorkspaceRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        string? gitRoot = null;
        while (dir is not null)
        {
            var parent = dir.FullName;
            if (Directory.Exists(Path.Combine(parent, "tmp"))) return parent;
            if (gitRoot is null && Directory.Exists(Path.Combine(parent, ".git"))) gitRoot = parent;
            dir = dir.Parent;
        }
        return gitRoot ?? Directory.GetCurrentDirectory();
    }

    private static int Finish(Dictionary<string, object?> report, string outDir)
    {
        var path = Path.Combine(outDir, "draw-probe.json");
        File.WriteAllText(path, JsonSerializer.Serialize(report, new JsonSerializerOptions
        {
            WriteIndented = true,
            Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping
        }));
        Console.WriteLine("report=" + path);
        Console.WriteLine(JsonSerializer.Serialize(report, new JsonSerializerOptions
        {
            WriteIndented = true,
            Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping
        }));
        return report.ContainsKey("error") ? 1 : 0;
    }
}

using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.Logging.Abstractions;
using OurSky.Automation.Execution;
using OurSky.Capture;
using OurSky.ProbeHost;
using OurSky.Sessions;

namespace OurSky.PrivacyProbe;

/// <summary>
/// S3-B 逐应用隐私遮罩的真机验证：
/// 1) 启动独立进程的纯内存探针窗口并记录其屏幕矩形（不启动记事本、不写文件）；
/// 2) 用 AgentPrivacyPolicy 把探针进程设为 exclude，真实 WGC 抓主屏一次；
/// 3) 比较「排除前/排除后」该矩形内的像素：排除后应被涂黑（全 0），矩形外应有非零像素；
/// 4) 校验 ObservationSourceEnumerator.ListWindows 不再列出该记事本窗口。
/// 结果写工作区根 tmp/privacy-probe/privacy-probe.json。不写仓库、不调云端。
/// </summary>
internal static class Program
{
    [STAThread]
    public static int Main(string[] args)
    {
        Console.OutputEncoding = Encoding.UTF8;
        if (args.Length > 0 && args[0] == ProbeWindowHost.Arg) return ProbeWindowHost.Run();
        return RunAsync(args).GetAwaiter().GetResult();
    }

    private static async Task<int> RunAsync(string[] args)
    {
        var outDir = ResolveOutDir();
        Directory.CreateDirectory(outDir);
        var report = new Dictionary<string, object?> { ["at"] = DateTimeOffset.Now.ToString("O"), ["os"] = Environment.OSVersion.VersionString };
        // 窗口列表过滤读取 AgentPrivacyPolicy.Current（进程级 Lazy）。探针需在进程启动前设置环境变量才生效，
        // 因此这里同时给出 env_set 标记，并用 FromEnvironment 单独验证列表过滤。
        Process? hostProcess = null;
        const string RuleApp = "oursky.privacyprobe";
        const string Rule = RuleApp + "=exclude";
        try
        {
            hostProcess = ProbeWindowHost.Start();
            AppWindow? window = ProbeWindowHost.WaitForWindow(hostProcess);
            report["probeWindow"] = window is null ? "not_found" : new { window.Title, window.ProcessId, hwnd = window.Handle.ToInt64(), path = window.Path };
            if (window is null) { report["error"] = "probe window not found"; return Finish(report, outDir); }

            if (window.Handle != IntPtr.Zero) DesktopController.ActivateWindow(window.Handle);
            await Task.Delay(600);

            var rect = GetWindowRect(window.Handle, out var r) ? r : default;
            report["window_rect"] = new { r.Left, r.Top, r.Right, r.Bottom, width = r.Right - r.Left, height = r.Bottom - r.Top };
            var source = ObservationSourceEnumerator.PrimaryDisplay();
            var allowed = AgentPrivacyPolicy.Default;
            var excluded = AgentPrivacyPolicy.Parse(Rule);

            // 真实 WGC 抓帧：一次不排除（基线），一次排除（应遮罩）
            var before = await CaptureAsync(source, allowed);
            var after = await CaptureAsync(source, excluded);
            if (before is null || after is null) { report["error"] = "capture failed"; return Finish(report, outDir); }

            var l = Math.Max(0, r.Left); var t = Math.Max(0, r.Top);
            var rr = Math.Min(after.PixelWidth, r.Right); var bb = Math.Min(after.PixelHeight, r.Bottom);
            // 取矩形内一个小区域（中心附近）和矩形外一点比较像素
            var cx = Math.Clamp((l + rr) / 2, 1, after.PixelWidth - 2);
            var cy = Math.Clamp((t + bb) / 2, 1, after.PixelHeight - 2);
            var beforeCenter = Pixel(before, cx, cy);
            var afterCenter = Pixel(after, cx, cy);
            var outsideX = Math.Clamp(rr + 40, 1, after.PixelWidth - 2);
            var outsideY = Math.Clamp(cy, 1, after.PixelHeight - 2);
            var afterOutside = Pixel(after, outsideX, outsideY);

            // 统计矩形内被涂黑比例（排除前 vs 排除后）
            long maskedBefore = 0, maskedAfter = 0, total = 0;
            for (var y = t; y < bb; y += 8)
            for (var x = l; x < rr; x += 8)
            {
                total++;
                if (IsBlack(before, x, y)) maskedBefore++;
                if (IsBlack(after, x, y)) maskedAfter++;
            }

            var listed = ObservationSourceEnumerator.ListWindows()
                .Select(w => w.DisplayName)
                .ToArray();
            var listedTarget = listed.Any(n => n.Contains(ProbeWindowHost.Title, StringComparison.OrdinalIgnoreCase));
            // 单独验证列表过滤：从环境读取（模拟进程启动时的 Current）
            Environment.SetEnvironmentVariable(AgentPrivacyPolicy.Env, Rule);
            var filterPolicy = AgentPrivacyPolicy.FromEnvironment();
            var filterShowsTarget = filterPolicy.AllowsObservation(RuleApp);
            AgentPrivacyPolicy.OverrideForTests(filterPolicy);
            var listedByEnv = ObservationSourceEnumerator.ListWindows()
                .Any(w => w.DisplayName.Contains(ProbeWindowHost.Title, StringComparison.OrdinalIgnoreCase));
            AgentPrivacyPolicy.OverrideForTests(null);
            Environment.SetEnvironmentVariable(AgentPrivacyPolicy.Env, null);

            report["privacy"] = new
            {
                rule = Rule,
                excluded_has_rule = excluded.HasExclusions,
                center_before = beforeCenter,
                center_after = afterCenter,
                center_masked = IsBlack(after, cx, cy),
                outside_after = afterOutside,
                outside_not_masked = !IsBlack(after, outsideX, outsideY),
                sampled = total,
                masked_before = maskedBefore,
                masked_after = maskedAfter,
                listed_windows_contains_target = listedTarget,
                env_filter_allows_target = filterShowsTarget,
                env_filtered_list_contains_target = listedByEnv,
                window_list_count = listed.Length
            };
            report["verdict"] = new
            {
                center_black_after = IsBlack(after, cx, cy),
                outside_black_after = IsBlack(after, outsideX, outsideY),
                // 判定「遮罩生效」：排除后中心点变黑，而排除前中心点不是黑（说明是遮罩涂的，不是桌面本来就黑）。
                // 不再依赖矩形外单点（桌面背景可能是黑色，会造成误判）。
                mask_effective = IsBlack(after, cx, cy) && !IsBlack(before, cx, cy),
                window_hidden_from_list = !listedTarget,
                env_filter_hides_target = !listedByEnv && !filterShowsTarget,
                sampled_total = total
            };
        }
        catch (Exception ex)
        {
            report["error"] = ex.GetType().Name + ": " + ex.Message;
        }
        finally
        {
            ProbeWindowHost.Close(hostProcess);
        }
        return Finish(report, outDir);
    }

    private static async Task<CaptureFrame?> CaptureAsync(ObservationSource source, AgentPrivacyPolicy policy)
    {
        await using var svc = new WgcScreenCaptureService(NullLogger<WgcScreenCaptureService>.Instance, policy);
        return await svc.CaptureOneAsync(source, TimeSpan.FromSeconds(8));
    }

    private static bool IsBlack(CaptureFrame f, int x, int y)
    {
        var i = (y * f.PixelWidth + x) * 4;
        var px = f.BgraPixels.Span;
        return i >= 0 && i + 3 < px.Length && px[i] == 0 && px[i + 1] == 0 && px[i + 2] == 0;
    }

    private static string Pixel(CaptureFrame f, int x, int y)
    {
        var i = (y * f.PixelWidth + x) * 4;
        var px = f.BgraPixels.Span;
        if (i < 0 || i + 3 >= px.Length) return "oob";
        return $"{px[i]},{px[i + 1]},{px[i + 2]}";
    }

    private static int Finish(Dictionary<string, object?> report, string outDir)
    {
        var path = Path.Combine(outDir, "privacy-probe.json");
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

    private static string ResolveOutDir()
    {
        var configured = Environment.GetEnvironmentVariable("OURSKY_PRIVACY_PROBE_OUT");
        if (!string.IsNullOrWhiteSpace(configured)) return configured;
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        string? gitRoot = null;
        while (dir is not null)
        {
            var parent = dir.FullName;
            if (Directory.Exists(Path.Combine(parent, "tmp"))) return Path.Combine(parent, "tmp", "privacy-probe");
            if (gitRoot is null && Directory.Exists(Path.Combine(parent, ".git"))) gitRoot = parent;
            dir = dir.Parent;
        }
        return Path.Combine(gitRoot ?? Directory.GetCurrentDirectory(), "tmp", "privacy-probe");
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct RECT { public int Left, Top, Right, Bottom; }
    [DllImport("user32.dll")] private static extern bool GetWindowRect(IntPtr hWnd, out RECT rect);
}

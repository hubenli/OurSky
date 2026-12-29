using System.Diagnostics;
using System.IO;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.Logging.Abstractions;
using OurSky.Capture;
using OurSky.Sessions;

namespace OurSky.CaptureSoak;

/// <summary>长时采集压测（2026-12-29）：单屏 WGC 连续流跑 N 分钟，记录 FPS、发布/合并/丢弃、失败、自愈次数、内存/CPU。</summary>
internal static class Program
{
    public static async Task<int> Main(string[] args)
    {
        Console.OutputEncoding = Encoding.UTF8;
        var minutes = 30.0;
        var secondsOverride = 0.0;
        var outRoot = Environment.GetEnvironmentVariable("OURSKY_SOAK_OUT");
        for (var i = 0; i < args.Length; i++)
        {
            if (args[i] == "--minutes" && i + 1 < args.Length && double.TryParse(args[i + 1], out var m)) minutes = m;
            else if (args[i] == "--seconds" && i + 1 < args.Length && double.TryParse(args[i + 1], out var s)) secondsOverride = s;
            else if (args[i] == "--out" && i + 1 < args.Length) outRoot = args[i + 1];
        }
        var duration = TimeSpan.FromSeconds(secondsOverride > 0 ? secondsOverride : minutes * 60);
        if (outRoot is null)
        {
            var workspace = FindWorkspaceRoot();
            outRoot = Path.Combine(workspace, "tmp", "capture-soak", DateTime.Now.ToString("yyyyMMdd-HHmmss"));
        }
        Directory.CreateDirectory(outRoot);
        var report = new Dictionary<string, object?>
        {
            ["at"] = DateTimeOffset.Now.ToString("O"),
            ["os"] = Environment.OSVersion.VersionString,
            ["planned_seconds"] = duration.TotalSeconds
        };
        var source = ObservationSourceEnumerator.PrimaryDisplay();
        var proc = Process.GetCurrentProcess();
        var cpu0 = proc.TotalProcessorTime;
        var ws0 = Environment.WorkingSet;
        var priv0 = proc.PrivateMemorySize64;
        long published = 0;
        var failureReasons = new List<string>();
        await using var capture = new WgcScreenCaptureService(NullLogger<WgcScreenCaptureService>.Instance);
        capture.FrameArrived += (_, _) => Interlocked.Increment(ref published);
        capture.CaptureFailed += (_, reason) => { lock (failureReasons) failureReasons.Add(reason.ToString()); };
        var sw = Stopwatch.StartNew();
        CaptureStats stats = new(0, 0, 0, 0, 0);
        var endedInGdi = false;
        var lastFailure = CaptureFailureReason.None;
        try
        {
            await capture.StartAsync(source);
            var sampleAt = DateTimeOffset.UtcNow + TimeSpan.FromSeconds(10);
            while (sw.Elapsed < duration)
            {
                await Task.Delay(250);
                if (DateTimeOffset.UtcNow >= sampleAt)
                {
                    var st = capture.Stats;
                    proc.Refresh();
                    Console.WriteLine($"[soak] {sw.Elapsed.TotalSeconds:0}s captured={st.FramesCaptured} published={st.FramesPublished} coalesced={st.ChangesCoalesced} stale={st.FramesDiscardedStale} gdi={capture.IsGdiFallback} rebuilds={capture.WgcRecoveryCount} ws={Environment.WorkingSet / 1048576}MB cpu={proc.TotalProcessorTime.TotalSeconds:0.0}s");
                    sampleAt = DateTimeOffset.UtcNow + TimeSpan.FromSeconds(10);
                }
            }
        }
        catch (Exception ex)
        {
            report["error"] = ex.GetType().Name + ": " + ex.Message;
        }
        finally
        {
            sw.Stop();
            // StopAsync 会重置 tracker；结束前的累计统计必须先快照。
            stats = capture.Stats;
            endedInGdi = capture.IsGdiFallback;
            lastFailure = capture.LastFailure;
            try { await capture.StopAsync(); } catch { }
        }
        proc.Refresh();
        var wall = Math.Max(0.001, sw.Elapsed.TotalSeconds);
        var cpu = (proc.TotalProcessorTime - cpu0).TotalSeconds;
        report["elapsed_seconds"] = Math.Round(wall, 2);
        report["stats"] = new
        {
            stats.FramesCaptured,
            stats.FramesPublished,
            stats.ChangesDetected,
            stats.ChangesCoalesced,
            stats.FramesDiscardedStale,
            subscribe_published = published
        };
        report["rates"] = new
        {
            captured_fps = Math.Round(stats.FramesCaptured / wall, 2),
            published_fps = Math.Round(stats.FramesPublished / wall, 2),
            coalesced_fps = Math.Round(stats.ChangesCoalesced / wall, 2),
            stale_discarded_fps = Math.Round(stats.FramesDiscardedStale / wall, 2)
        };
        report["recovery"] = new
        {
            wgc_rebuilds = capture.WgcRecoveryCount,
            ended_in_gdi_fallback = endedInGdi,
            last_failure = lastFailure.ToString()
        };
        report["failures"] = failureReasons;
        report["memory"] = new
        {
            working_set_start_mb = Math.Round(ws0 / 1048576.0, 1),
            working_set_end_mb = Math.Round(Environment.WorkingSet / 1048576.0, 1),
            private_start_mb = Math.Round(priv0 / 1048576.0, 1),
            private_end_mb = Math.Round(proc.PrivateMemorySize64 / 1048576.0, 1)
        };
        report["cpu"] = new
        {
            process_cpu_seconds = Math.Round(cpu, 2),
            avg_one_core_percent = Math.Round(cpu / wall * 100.0, 1)
        };
        var jsonPath = Path.Combine(outRoot, "soak.json");
        File.WriteAllText(jsonPath, JsonSerializer.Serialize(report, new JsonSerializerOptions { WriteIndented = true }));
        Console.WriteLine("soak=" + jsonPath);
        return report.ContainsKey("error") ? 1 : 0;
    }

    private static string FindWorkspaceRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        string? gitRoot = null;
        while (dir is not null)
        {
            if (Directory.Exists(Path.Combine(dir.FullName, "tmp"))) return dir.FullName;
            if (gitRoot is null && Directory.Exists(Path.Combine(dir.FullName, ".git"))) gitRoot = dir.FullName;
            dir = dir.Parent;
        }
        return gitRoot ?? Directory.GetCurrentDirectory();
    }
}

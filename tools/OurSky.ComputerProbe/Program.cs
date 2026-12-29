// P2-B2 过渡：旧 v1 执行链已标 [Obsolete]，本版本保留（一个版本后随旧链删除代码与测试）。届时移除本抑制。
#pragma warning disable CS0618
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Text.Encodings.Web;
using System.Text.Json;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using OurSky.Automation.Execution;
using OurSky.Capture;
using OurSky.Configuration;
using OurSky.Vision;
using OurSky.Vision.DeepSeek;

namespace OurSky.ComputerProbe;

/// <summary>
/// 真实画面 + 真实 DeepSeek 的只读规划探针：观察真实模型如何规划/定位，不派发任何鼠标或键盘动作。
/// 密钥只从当前进程环境读取，不打印；输出模型决策用于定位用户任务卡在哪一步。
/// </summary>
internal static class Program
{
    [STAThread]
    public static async Task<int> Main(string[] args)
    {
        var key = Environment.GetEnvironmentVariable("OURSKY_VISION_API_KEY");
        if (string.IsNullOrWhiteSpace(key))
        {
            Console.Error.WriteLine("OURSKY_VISION_API_KEY is not set.");
            return 2;
        }

        var instruction = string.Join(' ', args).Trim();
        if (instruction.Length == 0) instruction = "打开记事本，输入你好，然后停在记事本窗口。";
        var baseUrl = Environment.GetEnvironmentVariable("OURSKY_VISION_BASE_URL") ?? "https://api.deepseek.com";
        var model = Environment.GetEnvironmentVariable("OURSKY_VISION_MODEL") ?? "deepseek-flash";
        var maxTokens = int.TryParse(Environment.GetEnvironmentVariable("OURSKY_VISION_MAX_TOKENS"), out var mt) ? mt : 2048;
        var options = Options.Create(new CloudServicesOptions
        {
            Vision = new VisionServiceOptions
            {
                BaseUrl = baseUrl,
                ChatCompletionsPath = "/chat/completions",
                Model = model,
                MaxTokens = maxTokens,
                ThinkingEnabled = false,
                ApiKeySecretName = "OURSKY_VISION_API_KEY"
            }
        });
        var access = new VisionAccess(options);
        if (!access.Configure(true, key))
        {
            Console.Error.WriteLine("Cannot configure vision access.");
            return 2;
        }

        using var handler = new HttpClientHandler { AllowAutoRedirect = false };
        var proxy = Environment.GetEnvironmentVariable("OURSKY_VISION_PROXY");
        if (!string.IsNullOrWhiteSpace(proxy))
        {
            handler.Proxy = new WebProxy(proxy);
            handler.UseProxy = true;
        }
        using var http = new HttpClient(handler) { Timeout = TimeSpan.FromSeconds(90) };
        var client = new DeepSeekVisionClient(http, options, access, NullLogger<DeepSeekVisionClient>.Instance);
        var gate = new ImageRequestGate();
        var conversation = new RecentConversation();
        var planner = new DeepSeekComputerPlanner(client, gate, conversation);
        var debug = Environment.GetEnvironmentVariable("OURSKY_PROBE_DEBUG") == "1";
        if (debug)
        {
            WindowsComputerDriver.Trace = message => Console.WriteLine("[driver] " + message);
            DeepSeekComputerPlanner.ResponseObserver = body =>
            {
                try
                {
                    using var doc = JsonDocument.Parse(body);
                    var choice = doc.RootElement.GetProperty("choices")[0];
                    var raw = choice.GetProperty("message").GetProperty("content").GetString();
                    Console.WriteLine($"[raw finish={choice.GetProperty("finish_reason").GetString()} len={raw?.Length}] {raw}");
                }
                catch { Console.WriteLine("[raw unreadable envelope]"); }
            };
        }
        Console.OutputEncoding = System.Text.Encoding.UTF8;
        var json = new JsonSerializerOptions { WriteIndented = true, Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

        try
        {
            Console.WriteLine("== planning without frame ==");
            var planFirst = await planner.PlanAsync(instruction, null, default);
            Print(planFirst, json, null);
            if (planFirst.Status is not ("observe" or "plan")) return 0;

            Console.WriteLine("== capturing real primary display (WGC) ==");
            await using var capture = new WgcScreenCaptureService(NullLogger<WgcScreenCaptureService>.Instance);
            var source = ObservationSourceEnumerator.PrimaryDisplay();
            await capture.StartAsync(source);
            for (var i = 0; i < 80 && !capture.HasValidFrame; i++) await Task.Delay(50);
            var frame = capture.TryGetLatestFrame() ?? throw new InvalidOperationException("No WGC frame");
            var encoded = DeepSeekComputerPlanner.EncodeScene(frame);
            Console.WriteLine($"source={source.DisplayName} {frame.PixelWidth}x{frame.PixelHeight} rawBGRA={frame.BgraPixels.Length} jpeg={encoded.Length} gate={gate.CloudImageRequests}");

            var plan = planFirst;
            if (planFirst.Status == "observe")
            {
                Console.WriteLine("== replanning only because first status was observe ==");
                plan = await planner.PlanAsync(instruction, frame, default);
                Print(plan, json, null);
            }
            else
            {
                Console.WriteLine("== first response already contained the plan; keeping it (no replanning call) ==");
            }
            if (plan.Status != "plan" || plan.Steps is not { Length: > 0 }) return 0;

            if (Environment.GetEnvironmentVariable("OURSKY_PROBE_EXECUTE") == "1")
            {
                Console.WriteLine("== executing through real WindowsComputerDriver + ComputerTaskRunner ==");
                var mouse = new MousePriority();
                var counter = new ActionExecutionCounter();
                var desktop = new DesktopController(counter, mouse);
                var driver = new WindowsComputerDriver(desktop, counter, mouse);
                var runner = new ComputerTaskRunner(planner, driver, capture, mouse);
                ComputerTaskProgress? metrics = null;
                var elapsed = Stopwatch.StartNew();
                var result = await runner.RunAsync(instruction, plan.Steps, frame, (target, index) =>
                {
                    Console.WriteLine($"CONFIRM REQUIRED step={index + 1} target={target.Step.Target} control={target.Control} window={target.Window?.Title}");
                    return Task.FromException(new InvalidOperationException("诊断探针不自动批准敏感/高风险步骤。"));
                }, status => Console.WriteLine("[progress] " + status), default, progress => metrics = progress);
                Console.WriteLine("== result ==");
                Console.WriteLine(result);
                Console.WriteLine("== capability metrics ==");
                if (metrics is null)
                    Console.WriteLine("no_progress_callback");
                else
                    Console.WriteLine($"outcome=done elapsed_ms={elapsed.ElapsedMilliseconds} verified_actions={metrics.CompletedActions} "
                        + $"remaining={metrics.RemainingActions} plan_version={metrics.PlanVersion} replans={metrics.Replans} recoveries={metrics.Recoveries} "
                        + $"model_calls={metrics.ModelCalls} prompt_tokens={metrics.PromptTokens} completion_tokens={metrics.CompletionTokens}");
                return 0;
            }

            var foreground = DesktopController.GetForegroundWindow();
            var window = foreground == 0 ? null : DesktopController.FindWindow("当前窗口", foreground);
            Console.WriteLine($"foreground={window?.Title ?? "(unknown)"} exe={Path.GetFileName(window?.Path ?? "")}");

            var steps = plan.Steps;
            for (var next = 0; next < steps.Length; next++)
            {
                var checkMode = Environment.GetEnvironmentVariable("OURSKY_PROBE_CHECK");
                if (checkMode == "after-open" && steps[next].Kind != "OpenApp") continue;
                Console.WriteLine($"== grounding step {next + 1}/{steps.Length}: {steps[next].Kind} {steps[next].Target} ==");
                var decision = await planner.CheckAsync(instruction, steps, next, frame, default);
                Print(decision, json, steps[next]);
                if (checkMode == "after-open") break;
            }
            return 0;
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine($"{ex.GetType().Name}: {ex.Message}");
            return 1;
        }
    }

    private static void Print(ComputerDecision d, JsonSerializerOptions json, ComputerStep? step)
        => Console.WriteLine(JsonSerializer.Serialize(new
        {
            status = d.Status, message = d.Message, x = d.X, y = d.Y,
            steps = d.Steps?.Select((s, i) => new { index = i + 1, s.Kind, s.App, s.Target, s.Value, s.Sensitive, s.Expected })
        }, json));
}

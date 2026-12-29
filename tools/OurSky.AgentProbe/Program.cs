using System.Diagnostics;
using System.IO;
using System.Net.Http;
using System.Text;
using OurSky.Agent;

namespace OurSky.AgentProbe;

internal static class Program
{
    public static async Task<int> Main(string[] args)
    {
        Console.OutputEncoding = Encoding.UTF8;
        var baseUrl = Environment.GetEnvironmentVariable("OURSKY_AGENT_BASE_URL") ?? "";
        var key = Environment.GetEnvironmentVariable("OURSKY_AGENT_API_KEY") ?? "";
        var model = Environment.GetEnvironmentVariable("OURSKY_AGENT_MODEL") ?? "";
        if (string.IsNullOrWhiteSpace(baseUrl) || string.IsNullOrWhiteSpace(key) || string.IsNullOrWhiteSpace(model))
        {
            Console.Error.WriteLine("Set OURSKY_AGENT_BASE_URL / OURSKY_AGENT_API_KEY / OURSKY_AGENT_MODEL. Prefer tools/Run-AgentProbe.ps1 for routine tests.");
            return 2;
        }
        var goal = string.Join(' ', args).Trim();
        if (goal.Length == 0) goal = "请用 run_python 工具在沙箱中计算 17*23，然后把真实计算结果告诉我。不要访问网络。";
        var toolSet = (Environment.GetEnvironmentVariable("OURSKY_AGENT_TOOLS") ?? "scripts,files").Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var confirmIrreversible = Environment.GetEnvironmentVariable("OURSKY_AGENT_CONFIRM") == "1";
        var tempRoot = Path.Combine(Path.GetTempPath(), "oursky-agent-probe-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tempRoot);
        var fileEnv = Environment.GetEnvironmentVariable("OURSKY_AGENT_FILE_ROOT");
        var fileRoots = string.IsNullOrWhiteSpace(fileEnv) ? [tempRoot] : fileEnv.Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        BrowserAutomation? browser = null;
        try
        {
            var maxTokens = int.TryParse(Environment.GetEnvironmentVariable("OURSKY_AGENT_MAX_TOKENS"), out var mt) && mt > 0 ? mt : 2048;
            var options = new AgentModelOptions { BaseUrl = baseUrl, ApiKey = key, Model = model, MaxTokens = maxTokens };
            using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(120) };
            var client = new OpenAiAgentClient(http, options);
            var registry = new ToolRegistry();
            if (toolSet.Contains("scripts"))
                ScriptToolSet.Register(registry, new ScriptSandboxOptions { ArtifactRoot = tempRoot, Timeout = TimeSpan.FromSeconds(10) });
            if (toolSet.Contains("files"))
                FileToolSet.Register(registry, new FileToolOptions(fileRoots, fileRoots));
            if (toolSet.Contains("browser"))
            {
                var headless = Environment.GetEnvironmentVariable("OURSKY_AGENT_BROWSER_HEADLESS") == "1";
                var profile = Environment.GetEnvironmentVariable("OURSKY_AGENT_BROWSER_PROFILE");
                var browserOptions = new BrowserToolOptions { Headless = headless };
                if (!string.IsNullOrWhiteSpace(profile)) browserOptions = browserOptions with { UserDataDir = profile };
                else if (headless) browserOptions = browserOptions with { UserDataDir = Path.Combine(tempRoot, "browser-profile") };
                browser = new BrowserAutomation(browserOptions);
                BrowserToolSet.Register(registry, browser);
            }
            if (toolSet.Contains("gui")) GuiToolSet.Register(registry, new WindowsGuiBackend());
            var scheduler = new ToolScheduler(registry, confirmIrreversible: (_, _) => Task.FromResult(confirmIrreversible));
            var audit = new AgentAuditLog(new AgentAuditOptions { KnownSecrets = [key] });
            var loop = new AgentLoop(client, registry, scheduler, audit);
            Console.WriteLine("[probe] tools=" + string.Join(",", registry.Definitions.Select(d => d.Name).Order()) + $" confirm={confirmIrreversible} fileRoots={string.Join(";", fileRoots)}");
            var sw = Stopwatch.StartNew();
            var result = await loop.RunAsync(
                "你是 OurSky v0.2 工具代理。根据真实工具结果行动与回答，不编造执行结果。你可以自主选择已注册工具、读取真实结构化结果后继续决策。日常测试由本地 OpenAI 兼容桥提供。",
                goal, default, p => Console.WriteLine("[agent] " + p.Message));
            sw.Stop();
            Console.WriteLine("== result ==");
            Console.WriteLine(result.FinalMessage);
            Console.WriteLine("== metrics ==");
            Console.WriteLine($"outcome=done transport={result.Transport} elapsed_ms={sw.ElapsedMilliseconds} turns={result.Turns} model_calls={result.ModelCalls} tool_calls={result.ToolCalls} prompt_tokens={result.PromptTokens} completion_tokens={result.CompletionTokens}");
            Console.WriteLine("audit_log=" + result.AuditLogPath);
            return 0;
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine($"agent probe failed: {ex.GetType().Name}: {ex.Message}");
            return 1;
        }
        finally
        {
            if (browser is not null) await browser.DisposeAsync();
            try { Directory.Delete(tempRoot, true); } catch { }
        }
    }
}

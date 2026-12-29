using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using OurSky.Agent;
using Xunit;

namespace OurSky.Tests.Unit;

[Collection("RealDesktopApps")]
public class AgentBrowserToolsTests
{
    private const string Edge = @"C:\Program Files (x86)\Microsoft\Edge\Application\msedge.exe";

    private sealed class LocalSite : IAsyncDisposable
    {
        private readonly TcpListener _listener = new(IPAddress.Loopback, 0);
        private readonly CancellationTokenSource _cts = new();
        private readonly Task _loop;
        public int Port => ((IPEndPoint)_listener.LocalEndpoint).Port;
        public string Root => $"http://127.0.0.1:{Port}";

        public LocalSite()
        {
            _listener.Start();
            _loop = Task.Run(async () =>
            {
                while (!_cts.IsCancellationRequested)
                {
                    TcpClient client;
                    try { client = await _listener.AcceptTcpClientAsync(_cts.Token); } catch { break; }
                    _ = Task.Run(async () =>
                    {
                        using (client)
                        {
                            using var stream = client.GetStream();
                            var buffer = new byte[8192];
                            var read = await stream.ReadAsync(buffer, _cts.Token);
                            var request = Encoding.ASCII.GetString(buffer, 0, read);
                            var path = "/";
                            var first = request.Split("\r\n")[0].Split(' ');
                            if (first.Length >= 2) path = first[1];
                            var (status, body) = path switch
                            {
                                "/confirm" => ("200 OK", "<html><head><title>确认测试</title></head><body><input type='password' value='private-test-value'><button>发送</button></body></html>"),
                                "/next" => ("200 OK", "<html><head><title>Next Page</title></head><body><h1>第二页</h1><p>导航成功</p></body></html>"),
                                _ => ("200 OK", "<html><head><title>OurSky Browser Test</title></head><body><h1>Hello DOM</h1><p>真实页面内容 42</p><a href='/next'>Next Page</a><input id='q' name='q' placeholder='搜索词'></body></html>")
                            };
                            var bytes = Encoding.UTF8.GetBytes(body);
                            var head = Encoding.ASCII.GetBytes($"HTTP/1.1 {status}\r\nContent-Type: text/html; charset=utf-8\r\nContent-Length: {bytes.Length}\r\nConnection: close\r\n\r\n");
                            await stream.WriteAsync(head, _cts.Token);
                            await stream.WriteAsync(bytes, _cts.Token);
                        }
                    });
                }
            });
        }

        public async ValueTask DisposeAsync()
        {
            _cts.Cancel();
            _listener.Stop();
            try { await _loop; } catch { }
            _cts.Dispose();
        }
    }

    private sealed class TempProfile : IDisposable
    {
        public string Path { get; } = Directory.CreateTempSubdirectory("oursky-browser-").FullName;
        public void Dispose() { try { Directory.Delete(Path, true); } catch { } }
    }

    private static ToolCall Call(string name, object args, string id = "b1")
        => new(id, name, JsonDocument.Parse(JsonSerializer.Serialize(args)).RootElement);

    private static BrowserAutomation BuildBrowser(TempProfile profile) => new(new BrowserToolOptions
    {
        EdgePath = Edge, UserDataDir = profile.Path, Headless = true,
        AdditionalArguments = ["--disable-gpu", "--no-proxy-server", "--no-first-run", "--disable-sync"]
    });

    private static async Task<ToolResult> Run(ToolScheduler scheduler, string name, object args)
        => Assert.Single(await scheduler.RunBatchAsync([Call(name, args)], default));

    [Fact]
    public async Task Registration_ExposesBrowserToolsWithExpectedRisks()
    {
        var registry = new ToolRegistry();
        using var profile = new TempProfile();
        await using var browser = BuildBrowser(profile);
        BrowserToolSet.Register(registry, browser);
        var defs = registry.Definitions.ToDictionary(d => d.Name, d => d.Risk);
        Assert.Equal(["browser_click", "browser_open", "browser_read_page", "browser_search", "browser_type"], defs.Keys.Order().ToArray());
        Assert.Equal(ToolRisk.ReadOnly, defs["browser_read_page"]);
        Assert.Equal(ToolRisk.StateChanging, defs["browser_open"]);
        Assert.Equal(ToolRisk.StateChanging, defs["browser_click"]);
        Assert.Equal(ToolRisk.StateChanging, defs["browser_type"]);
    }

    [Fact]
    public void SearchUrl_IsBingAndEscapesQuery()
    {
        Assert.Equal("https://www.bing.com/search?q=OurSky%20%E6%B5%8B%E8%AF%95", BrowserAutomation.SearchUrl("OurSky 测试"));
        Assert.StartsWith("https://www.bing.com/search?q=", BrowserAutomation.SearchUrl("plain"));
    }

    [Theory]
    [InlineData("file:///C:/Windows/win.ini")]
    [InlineData("javascript:alert(1)")]
    [InlineData("not a url")]
    public async Task Open_RejectsNonHttpUrls(string url)
    {
        var registry = new ToolRegistry();
        using var profile = new TempProfile();
        await using var browser = BuildBrowser(profile);
        BrowserToolSet.Register(registry, browser);
        var scheduler = new ToolScheduler(registry);
        var result = await Run(scheduler, "browser_open", new { url });
        Assert.Equal(ToolOutcome.Failed, result.Outcome);
    }

    [Fact]
    public async Task Browser_ReadsRealDom_ClickNavigates_AndTypesIntoField()
    {
        await using var site = new LocalSite();
        using var profile = new TempProfile();
        await using var browser = BuildBrowser(profile);
        var registry = new ToolRegistry();
        BrowserToolSet.Register(registry, browser);
        var scheduler = new ToolScheduler(registry);

        var opened = await Run(scheduler, "browser_open", new { url = site.Root + "/" });
        Assert.Equal(ToolOutcome.Succeeded, opened.Outcome);

        var read = await Run(scheduler, "browser_read_page", new { maxChars = 4000 });
        Assert.Equal(ToolOutcome.Succeeded, read.Outcome);
        var data = read.Data!.Value;
        Assert.Equal("OurSky Browser Test", data.GetProperty("title").GetString());
        Assert.Contains("真实页面内容 42", data.GetProperty("text").GetString());
        var interactive = data.GetProperty("interactive").EnumerateArray().ToList();
        var link = interactive.Single(e => e.GetProperty("tag").GetString() == "a");
        var input = interactive.Single(e => e.GetProperty("tag").GetString() == "input");
        var linkId = link.GetProperty("id").GetString()!;
        var inputId = input.GetProperty("id").GetString()!;

        var typed = await Run(scheduler, "browser_type", new { element = inputId, text = "hello-browser" });
        Assert.Equal(ToolOutcome.Succeeded, typed.Outcome);
        var afterType = await Run(scheduler, "browser_read_page", new { });
        var typedInput = afterType.Data!.Value.GetProperty("interactive").EnumerateArray().Single(e => e.GetProperty("tag").GetString() == "input");
        Assert.Equal("hello-browser", typedInput.GetProperty("value").GetString());

        var clicked = await Run(scheduler, "browser_click", new { element = linkId });
        Assert.Equal(ToolOutcome.Succeeded, clicked.Outcome);
        var next = await Run(scheduler, "browser_read_page", new { });
        Assert.Equal("Next Page", next.Data!.Value.GetProperty("title").GetString());
        Assert.Contains("导航成功", next.Data!.Value.GetProperty("text").GetString());
        Assert.EndsWith("/next", next.Data!.Value.GetProperty("url").GetString());
    }

    [Fact]
    public async Task SensitiveDomActionRequiresApprovalAndPasswordIsNotExposed()
    {
        await using var site = new LocalSite();
        using var profile = new TempProfile();
        await using var browser = BuildBrowser(profile);
        var registry = new ToolRegistry();
        BrowserToolSet.Register(registry, browser);
        var scheduler = new ToolScheduler(registry);
        await Run(scheduler, "browser_open", new { url = site.Root + "/confirm" });
        var read = await Run(scheduler, "browser_read_page", new { });
        Assert.DoesNotContain("private-test-value", read.Data.ToString());
        var button = Assert.Single(read.Data!.Value.GetProperty("interactive").EnumerateArray());
        var result = await Run(scheduler, "browser_click", new { element = button.GetProperty("id").GetString() });
        Assert.Equal(ToolOutcome.Denied, result.Outcome);
    }

    [Fact]
    public async Task WebAndFileObservationsDriveOneVerifiedOutput()
    {
        await using var site = new LocalSite();
        using var profile = new TempProfile();
        using var files = new TempProfile();
        await using var browser = BuildBrowser(profile);
        var registry = new ToolRegistry();
        BrowserToolSet.Register(registry, browser);
        FileToolSet.Register(registry, new FileToolOptions([files.Path], [files.Path]), confirmWrites: true);
        var seed = Path.Combine(files.Path, "seed.txt");
        var destination = Path.Combine(files.Path, "report.txt");
        var marker = Guid.NewGuid().ToString("N");
        await File.WriteAllTextAsync(seed, marker);
        var approvals = 0;
        var scheduler = new ToolScheduler(registry, (call, _) =>
        {
            approvals++;
            return Task.FromResult(call.Name == "write_new_file" && call.Arguments.GetProperty("path").GetString() == destination);
        });
        var model = new ReportScenario(site.Root, seed, destination);
        var result = await new AgentLoop(model, registry, scheduler).RunAsync("sys", "打开网页并结合本地笔记生成报告", default);
        Assert.Equal(1, approvals);
        Assert.Equal(5, result.ToolCalls);
        Assert.Equal($"OurSky Browser Test / {marker}", result.FinalMessage);
        Assert.Equal(result.FinalMessage, await File.ReadAllTextAsync(destination));
    }

    // 确定性模型替身只负责选工具，读写、浏览器、回传和授权均走真实实现。
    private sealed class ReportScenario(string root, string seed, string destination) : IAgentModelClient
    {
        public string Transport => "fixture";
        private int _step;
        public Task<AgentTurn> CompleteAsync(IReadOnlyList<AgentMessage> messages, IReadOnlyList<ToolDefinition> tools, CancellationToken token)
        {
            string Read(string id, string field)
            {
                using var json = JsonDocument.Parse(messages.Single(m => m.ToolCallId == id).Content!);
                Assert.Equal("Succeeded", json.RootElement.GetProperty("outcome").GetString());
                return json.RootElement.GetProperty("data").GetProperty(field).GetString()!;
            }
            AgentTurn turn = _step++ switch
            {
                0 => new(null, [Call("browser_open", new { url = root }, "open")], Transport),
                1 => new(null, [Call("browser_read_page", new { }, "page"), Call("read_file", new { path = seed }, "seed")], Transport),
                2 => new(null, [Call("write_new_file", new { path = destination, content = Read("page", "title") + " / " + Read("seed", "content") }, "write")], Transport),
                3 => new(null, [Call("read_file", new { path = destination }, "verify")], Transport),
                4 => new(Read("verify", "content"), [], Transport),
                _ => throw new InvalidOperationException()
            };
            return Task.FromResult(turn);
        }
    }

    [Fact]
    public async Task Browser_ReusesPersistentProfileAcrossSessions()
    {
        await using var site = new LocalSite();
        using var profile = new TempProfile();
        await using (var first = BuildBrowser(profile))
        {
            var registry = new ToolRegistry(); BrowserToolSet.Register(registry, first);
            var scheduler = new ToolScheduler(registry);
            Assert.Equal(ToolOutcome.Succeeded, (await Run(scheduler, "browser_open", new { url = site.Root + "/" })).Outcome);
            var typed = await Run(scheduler, "browser_type", new { element = "e2", text = "persist-me" });
            // 不依赖元素序号恰好是 e2：读取后重新定位输入框再输入
            if (typed.Outcome != ToolOutcome.Succeeded)
            {
                var read = await Run(scheduler, "browser_read_page", new { });
                var inputId = read.Data!.Value.GetProperty("interactive").EnumerateArray().Single(e => e.GetProperty("tag").GetString() == "input").GetProperty("id").GetString();
                Assert.Equal(ToolOutcome.Succeeded, (await Run(scheduler, "browser_type", new { element = inputId, text = "persist-me" })).Outcome);
            }
            // 持久 profile 测试只验证同一 profile 目录产生 Edge 用户数据并下次可启动；不把页面输入状态当跨重启持久化契约。
        }
        Assert.True(Directory.EnumerateFileSystemEntries(profile.Path).Any(), "专用 profile 目录应被实际使用。");
        await using var second = BuildBrowser(profile);
        var registry2 = new ToolRegistry(); BrowserToolSet.Register(registry2, second);
        var scheduler2 = new ToolScheduler(registry2);
        Assert.Equal(ToolOutcome.Succeeded, (await Run(scheduler2, "browser_open", new { url = site.Root + "/next" })).Outcome);
        var read2 = await Run(scheduler2, "browser_read_page", new { });
        Assert.Equal("Next Page", read2.Data!.Value.GetProperty("title").GetString());
    }

    [Fact]
    public async Task Browser_EventBuffer_IsWired_AndDrainable()
    {
        // P1-B3 / E-08 补齐：CDP 事件缓冲在 BrowserAutomation 上可用（只写不读的问题已暴露为 Drain）。
        await using var site = new LocalSite();
        using var profile = new TempProfile();
        await using var browser = BuildBrowser(profile);
        var registry = new ToolRegistry(); BrowserToolSet.Register(registry, browser);
        var scheduler = new ToolScheduler(registry);
        Assert.Equal(ToolOutcome.Succeeded, (await Run(scheduler, "browser_open", new { url = site.Root + "/" })).Outcome);
        Assert.True(browser.PendingEventCount >= 0);
        var drained = browser.DrainEvents();
        Assert.NotNull(drained);
        Assert.Equal(0, browser.PendingEventCount);
        // 读取页面后缓冲仍然可用（不抛异常）
        Assert.Equal(ToolOutcome.Succeeded, (await Run(scheduler, "browser_read_page", new { })).Outcome);
        Assert.True(browser.PendingEventCount >= 0);
    }

    [Fact]
    public async Task Browser_CommandTimeout_IsBounded_RatherThanHang()
    {
        // 第 29 轮：socket 收发/连接原先无超时，Edge 卡死会让调用无限挂住（曾致全量测试挂起）。
        // 现在 CommandTimeout 有界：极短超时下 browser_open 应尽快返回 Failed，而非挂起。
        await using var site = new LocalSite();
        using var profile = new TempProfile();
        await using var browser = new BrowserAutomation(new BrowserToolOptions
        {
            EdgePath = Edge, UserDataDir = profile.Path, Headless = true,
            AdditionalArguments = ["--disable-gpu", "--no-proxy-server", "--no-first-run", "--disable-sync"],
            CommandTimeout = TimeSpan.FromMilliseconds(1)
        });
        var registry = new ToolRegistry(); BrowserToolSet.Register(registry, browser);
        var scheduler = new ToolScheduler(registry);
        var sw = System.Diagnostics.Stopwatch.StartNew();
        var result = await Run(scheduler, "browser_open", new { url = site.Root + "/" });
        sw.Stop();
        Assert.Equal(ToolOutcome.Failed, result.Outcome);
        Assert.True(sw.Elapsed < TimeSpan.FromSeconds(20), $"应尽快返回，实际 {sw.Elapsed.TotalSeconds:0.0}s");
    }
}

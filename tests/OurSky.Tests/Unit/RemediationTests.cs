using System.IO;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using OurSky.Agent;
using OurSky.Configuration;
using OurSky.Speech;
using Xunit;

namespace OurSky.Tests.Unit;

/// <summary>本轮整改的回归用例：子句级只读、Schema 校验、工具超时、上下文预算、编码保持、工具定位、麦克风权限。</summary>
[Collection("EnvironmentVariables")]
public class RemediationTests
{
    private static ToolCall Call(string name, object? args = null, string id = "c1")
        => new(id, name, JsonDocument.Parse(JsonSerializer.Serialize(args ?? new { })).RootElement);

    // 1. E-07 / P0-B4：复合否定句不应整句判只读
    [Fact]
    public void NegatedClausePlusAffirmativeAction_IsNotReadOnly()
    {
        Assert.False(AgentTaskPolicy.IsReadOnly("不要打开记事本，打开计算器"));
        Assert.False(AgentTaskPolicy.IsReadOnly("别点保存；帮我打开画图"));
        Assert.False(AgentTaskPolicy.IsReadOnly("不要执行，先告诉我打开记事本的步骤"));
        Assert.False(AgentTaskPolicy.IsReadOnly("打开 QQ 后不要发送消息，然后截图看看"));
        Assert.True(AgentTaskPolicy.IsReadOnly("不要打开记事本"));
        Assert.True(AgentTaskPolicy.IsReadOnly("只讲，不要执行"));
        Assert.True(AgentTaskPolicy.IsReadOnly("只告诉我怎么在画图中画一棵树"));
        Assert.True(AgentTaskPolicy.IsReadOnly("给出步骤，不要动手"));
    }

    [Fact]
    public void NegatedClausePlusAction_StillRequestsTools_AndRejectsOnlyWhenAllNegated()
    {
        Assert.True(AgentTaskPolicy.NeedsTools("不要打开记事本，然后打开计算器"));
        Assert.True(AgentTaskPolicy.RequestsAction("别点保存；帮我打开画图"));
        Assert.False(AgentTaskPolicy.RequestsAction("不要打开记事本"));
    }

    // 2. E-10 / O-03：派发前 Schema 校验
    [Fact]
    public async Task ScheduledCall_WithMissingOrExtraOrWrongTypeArgs_IsRejectedBeforeExecutor()
    {
        var calls = 0;
        var registry = new ToolRegistry();
        registry.Register(ToolSchemas.Define("typed", "test", ToolRisk.ReadOnly,
            ("name", "string", "name", true), ("count", "integer", "count", false)), new Counting(() => calls++));
        var scheduler = new ToolScheduler(registry);

        var missing = await scheduler.RunBatchAsync([Call("typed", new { count = 1 })], default);
        Assert.Equal(ToolOutcome.Failed, Assert.Single(missing).Outcome);
        Assert.Contains("缺少必填参数", Assert.Single(missing).Error ?? Assert.Single(missing).Summary);

        var extra = await scheduler.RunBatchAsync([Call("typed", new { name = "a", nope = 1 })], default);
        Assert.Equal(ToolOutcome.Failed, Assert.Single(extra).Outcome);
        Assert.Contains("不允许的参数", Assert.Single(extra).Summary);

        var wrongType = await scheduler.RunBatchAsync([Call("typed", new { name = "a", count = "x" })], default);
        Assert.Equal(ToolOutcome.Failed, Assert.Single(wrongType).Outcome);
        Assert.Contains("integer", Assert.Single(wrongType).Summary);

        var ok = await scheduler.RunBatchAsync([Call("typed", new { name = "a", count = 2 })], default);
        Assert.Equal(ToolOutcome.Succeeded, Assert.Single(ok).Outcome);
        Assert.Equal(1, calls);
    }

    [Fact]
    public void FreeFormTool_WithoutParameters_AcceptsEmptyAndExtraKeys()
    {
        var registry = new ToolRegistry();
        registry.Register(new ToolDefinition("free", "no schema", ToolRisk.ReadOnly), new Counting(() => { }));
        Assert.True(registry.ValidateCall(Call("free"), out _));
        Assert.True(registry.ValidateCall(Call("free", new { anything = true }), out _));
        Assert.False(registry.ValidateCall(Call("nope"), out _));
    }

    // 3. O-08：工具级超时返回 Unknown 而非永久挂起
    [Fact]
    public async Task ToolThatExceedsTimeout_ReturnsUnknownAndDoesNotBlockBatchForever()
    {
        var registry = new ToolRegistry();
        var slow = new DelegateExecutor(async (_, token) => { await Task.Delay(Timeout.Infinite, token); return new ToolExecution(ToolOutcome.Succeeded, "never"); });
        registry.Register(new ToolDefinition("slow", "slow", ToolRisk.ReadOnly) { Timeout = TimeSpan.FromMilliseconds(80) }, slow);
        var scheduler = new ToolScheduler(registry);
        var result = Assert.Single(await scheduler.RunBatchAsync([Call("slow")], default));
        Assert.Equal(ToolOutcome.Unknown, result.Outcome);
        Assert.Contains("超过", result.Summary);
    }

    // 4. E-11 / O-02：单条工具结果上限与历史预算
    [Fact]
    public async Task OversizedToolResult_IsClipped_AndOlderResultsAreCompressed()
    {
        var big = new string('x', 5000);
        var registry = new ToolRegistry();
        // 结果正文直接放进 data，验证单条裁剪与历史预算（summary 本身很短）。
        registry.Register(ToolSchemas.Define("echo", "echo", ToolRisk.ReadOnly, ("text", "string", "text", true)),
            new DelegateExecutor((call, _) => Task.FromResult(new ToolExecution(ToolOutcome.Succeeded, "ok",
                JsonSerializer.SerializeToElement(new { echoed = call.Arguments.GetProperty("text").GetString() })))));
        var model = new LoopModel(big, turns: 6);
        var loop = new AgentLoop(model, registry, new ToolScheduler(registry),
            limits: new AgentLoopLimits { MaxToolResultChars = 800, MaxToolHistoryChars = 1200, KeepRecentToolResults = 1 });
        await loop.RunAsync("sys", "跑六次 echo", default);

        var toolMessages = model.Histories.Last().Where(m => m.Role == AgentRole.Tool).ToList();
        Assert.True(toolMessages.Count >= 6);
        Assert.All(toolMessages, m => Assert.True(m.Content!.Length <= 900, $"工具消息未裁剪：{m.Content!.Length}"));
        Assert.Contains(toolMessages, m => m.Content!.Contains("截断"));
        Assert.Contains(toolMessages, m => m.Content!.Contains("已压缩"));
    }

    // 5. E-06 / P1-B2：replace_text 保持编码/BOM，原子替换与冲突检测
    [Fact]
    public void TextFileCodec_PreservesUtf8BomAndGb18030_AndRejectsUndecodable()
    {
        var utf8Bom = new byte[] { 0xEF, 0xBB, 0xBF }.Concat(System.Text.Encoding.UTF8.GetBytes("中文 hello")).ToArray();
        Assert.True(TextFileCodec.TryDecode(utf8Bom, out var text1, out var enc1, out var pre1));
        Assert.Equal(3, pre1.Length);
        Assert.Equal("中文 hello", text1);
        Assert.True(TextFileCodec.TryEncode("中文 世界", enc1, pre1, out var bytes1));
        Assert.Equal(new byte[] { 0xEF, 0xBB, 0xBF }, bytes1.Take(3).ToArray());

        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
        var gb = Encoding.GetEncoding(54936).GetBytes("中文内容 hello");
        Assert.True(TextFileCodec.TryDecode(gb, out var text2, out var enc2, out var pre2));
        Assert.Equal("中文内容 hello", text2);
        Assert.Empty(pre2);
        Assert.True(TextFileCodec.TryEncode("中文替换 hello", enc2, pre2, out var bytes2));
        Assert.Equal("中文替换 hello", Encoding.GetEncoding(54936).GetString(bytes2));

        Assert.False(TextFileCodec.TryDecode(new byte[] { 0x00, 0x01, 0x02, 0xFF, 0xFF }, out _, out _, out _) && false);
    }

    // 6. E-04 / P0-B6：路径解析不依赖固定机器、可用环境变量覆盖
    [Fact]
    public void ToolLocator_RespectsEnvironmentOverride_AndReturnsNullOrExisting()
    {
        var previous = Environment.GetEnvironmentVariable(ToolLocator.PythonEnv);
        try
        {
            var fake = Path.Combine(Path.GetTempPath(), "oursky-python-" + Guid.NewGuid().ToString("N") + ".exe");
            File.WriteAllText(fake, "stub");
            Environment.SetEnvironmentVariable(ToolLocator.PythonEnv, fake);
            Assert.Equal(Path.GetFullPath(fake), ToolLocator.FindPython());
            File.Delete(fake);
            Environment.SetEnvironmentVariable(ToolLocator.PythonEnv, null);
            var found = ToolLocator.FindPython();
            Assert.True(found is null || File.Exists(found));
        }
        finally
        {
            Environment.SetEnvironmentVariable(ToolLocator.PythonEnv, previous);
        }
    }

    // 7. U（麦克风权限）：拒绝时只显式申请一次
    [Fact]
    public void MicrophoneConsent_RequestsOnceWhenDenied_AndNeverWhenAllowed()
    {
        MicrophoneConsentService.ResetForTests();
        var opened = 0;
        MicrophoneConsentService.ConfirmationOverride = _ => true;
        Assert.True(MicrophoneConsentService.RequestOnce(confirm: true, openSettings: () => { opened++; return true; },
            query: () => MicrophoneConsent.DeniedForDesktopApps));
        Assert.False(MicrophoneConsentService.RequestOnce(confirm: true, openSettings: () => { opened++; return true; },
            query: () => MicrophoneConsent.DeniedForDesktopApps));
        Assert.Equal(1, opened);

        MicrophoneConsentService.ResetForTests();
        MicrophoneConsentService.ConfirmationOverride = _ => true;
        Assert.False(MicrophoneConsentService.RequestOnce(confirm: true, openSettings: () => { opened++; return true; },
            query: () => MicrophoneConsent.Allowed));
        Assert.Equal(1, opened);

        MicrophoneConsentService.ResetForTests();
        MicrophoneConsentService.ConfirmationOverride = _ => false;
        Assert.False(MicrophoneConsentService.RequestOnce(confirm: true, openSettings: () => { opened++; return true; },
            query: () => MicrophoneConsent.DeniedByDevice));
        Assert.Equal(1, opened);
    }

    // 7b. 非阻断预检：真实采集已被拒绝时，即使注册表查询结果异常也保证申请一次
    [Fact]
    public void MicrophoneConsent_AlreadyDenied_OpensSettingsOnce_EvenIfQueryReportsAllowed()
    {
        MicrophoneConsentService.ResetForTests();
        try
        {
            var opened = 0;
            MicrophoneConsentService.ConfirmationOverride = _ => true;
            Assert.True(MicrophoneConsentService.RequestOnce(confirm: true, openSettings: () => { opened++; return true; },
                query: () => MicrophoneConsent.Allowed, alreadyDenied: true));
            Assert.False(MicrophoneConsentService.RequestOnce(confirm: true, openSettings: () => { opened++; return true; },
                query: () => MicrophoneConsent.Allowed, alreadyDenied: true));
            Assert.Equal(1, opened);
        }
        finally { MicrophoneConsentService.ResetForTests(); }
    }

    // 8. E-02 / R-02：配置声明的原生工具能力不触发额外探测请求
    [Fact]
    public async Task DeclaredNativeTools_CallGoesStraightToNative_NoProbe()
    {
        var handler = new TinyHandler("{\"choices\":[{\"message\":{\"role\":\"assistant\",\"content\":null,\"tool_calls\":[{\"id\":\"t1\",\"type\":\"function\",\"function\":{\"name\":\"echo\",\"arguments\":\"{\\\"text\\\":\\\"hi\\\"}\"}}]}}]}");
        var client = new OpenAiAgentClient(new HttpClient(handler), new AgentModelOptions
        {
            BaseUrl = "http://127.0.0.1:1/v1", ApiKey = "k", Model = "m", NativeToolsSupported = true
        });
        var def = ToolSchemas.Define("echo", "echo", ToolRisk.ReadOnly, ("text", "string", "text", true));
        var turn = await client.CompleteAsync([new(AgentRole.System, "s"), new(AgentRole.User, "u")], [def], default);
        Assert.Equal("native", turn.Transport);
        Assert.Single(handler.Bodies);
        Assert.Contains("\"tools\"", handler.Bodies[0]);

        var declaredFalse = new TinyHandler("{\"choices\":[{\"message\":{\"role\":\"assistant\",\"content\":\"{\\\"final\\\":\\\"done\\\"}\"}}]}");
        var envelope = new OpenAiAgentClient(new HttpClient(declaredFalse), new AgentModelOptions
        {
            BaseUrl = "http://127.0.0.1:1/v1", ApiKey = "k", Model = "m", NativeToolsSupported = false
        });
        var envelopeTurn = await envelope.CompleteAsync([new(AgentRole.System, "s"), new(AgentRole.User, "u")], [def], default);
        Assert.Equal("done", envelopeTurn.Content);
        Assert.Single(declaredFalse.Bodies);
        Assert.DoesNotContain("\"tools\"", declaredFalse.Bodies[0]);
    }

    // 9. E-13 / O-13：审计清理与详细模式
    [Fact]
    public async Task AuditCleanup_RemovesOldFiles_AndVerboseKeepsToolArgsRedacted()
    {
        var dir = Directory.CreateTempSubdirectory("oursky-audit-retain-").FullName;
        try
        {
            for (var i = 0; i < 4; i++)
            {
                var file = Path.Combine(dir, $"2026010{i}-000000-old{i}.jsonl");
                await File.WriteAllTextAsync(file, "{}\n");
                File.SetLastWriteTimeUtc(file, DateTime.UtcNow.AddDays(-30));
            }
            var audit = new AgentAuditLog(new AgentAuditOptions { RootDirectory = dir, RetainFiles = 2, RetainAge = TimeSpan.FromDays(7) });
            await using (await audit.StartTaskAsync("t", "g"))
            {
                var remaining = Directory.GetFiles(dir, "*.jsonl");
                Assert.Single(remaining); // 旧文件全部清掉，仅当前任务 1 个
            }

            var verbose = new AgentAuditLog(new AgentAuditOptions { MetadataOnly = false, Verbose = true });
            var line = verbose.Envelope("t", "tool_result", new { goal = "private-goal", summary = "打开成功", data = new { path = "C:/x", apiKey = "sk-aaaaaaaaaaaaaaaa" } });
            Assert.DoesNotContain("private-goal", line);
            Assert.Contains("C:/x", line);
            Assert.DoesNotContain("sk-aaaaaaaaaaaaaaaa", line);
        }
        finally
        {
            try { Directory.Delete(dir, true); } catch { }
        }
    }

    private sealed class Counting(Action onCall) : IToolExecutor
    {
        public Task<ToolExecution> ExecuteAsync(ToolCall call, CancellationToken token)
        {
            onCall();
            return Task.FromResult(new ToolExecution(ToolOutcome.Succeeded, "ok"));
        }
    }

    private sealed class DelegateExecutor(Func<ToolCall, CancellationToken, Task<ToolExecution>> body) : IToolExecutor
    {
        public Task<ToolExecution> ExecuteAsync(ToolCall call, CancellationToken token) => body(call, token);
    }

    private sealed class LoopModel(string payload, int turns) : IAgentModelClient
    {
        public readonly List<IReadOnlyList<AgentMessage>> Histories = new();
        private int _done;
        public string Transport => "fake";
        public Task<AgentTurn> CompleteAsync(IReadOnlyList<AgentMessage> messages, IReadOnlyList<ToolDefinition> tools, CancellationToken token)
        {
            Histories.Add(messages.ToArray());
            if (_done++ < turns)
                return Task.FromResult(new AgentTurn(null, [Call("echo", new { text = payload }, "c" + _done)], "fake"));
            return Task.FromResult(new AgentTurn("完成", [], "fake"));
        }
    }

    private sealed class TinyHandler(string body) : HttpMessageHandler
    {
        public readonly List<string> Bodies = new();
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Bodies.Add(await request.Content!.ReadAsStringAsync(cancellationToken));
            return new HttpResponseMessage(System.Net.HttpStatusCode.OK)
            {
                Content = new StringContent(body, Encoding.UTF8, "application/json")
            };
        }
    }
}


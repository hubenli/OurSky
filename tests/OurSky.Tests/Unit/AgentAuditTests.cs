using System.IO;
using System.Text.Json;
using OurSky.Agent;
using Xunit;

namespace OurSky.Tests.Unit;

public class AgentAuditTests
{
    [Fact]
    public void DesktopDiagnosticsKeepToolNamesWithoutUserOrScreenContent()
    {
        var audit = new AgentAuditLog(new AgentAuditOptions { MetadataOnly = true });
        var line = audit.Envelope("task", "model_turn", new
        {
            goal = "private-goal", data = new { text = "private-content" }, summary = "private-title",
            error = "private-error-detail", errorCode = "gui_error",
            calls = new[] { new { name = "type_text", arguments = new { text = "private-input" } } }
        });
        Assert.DoesNotContain("private-", line);
        Assert.Contains("type_text", line);
        Assert.Contains("gui_error", line);
    }

    private sealed class TempDir : IDisposable
    {
        public string Path { get; } = Directory.CreateTempSubdirectory("oursky-audit-").FullName;
        public void Dispose() { try { Directory.Delete(Path, true); } catch { } }
    }

    private sealed class EchoWithSecret : IToolExecutor
    {
        public Task<ToolExecution> ExecuteAsync(ToolCall call, CancellationToken token)
        {
            var text = call.Arguments.GetProperty("text").GetString()!;
            return Task.FromResult(new ToolExecution(ToolOutcome.Succeeded, "echo " + text,
                JsonSerializer.SerializeToElement(new { echoed = text, token = "inline-token-123", apiKey = "inline-key-456" })));
        }
    }

    private sealed class FakeModel(params AgentTurn[] turns) : IAgentModelClient
    {
        private int _i;
        public string Transport => "fake";
        public Task<AgentTurn> CompleteAsync(IReadOnlyList<AgentMessage> messages, IReadOnlyList<ToolDefinition> tools, CancellationToken token)
            => Task.FromResult(turns[_i++]);
    }

    [Fact]
    public async Task AgentLoop_PersistsRedactedJsonl_WithToolScriptArgsOutputsAndMetrics()
    {
        using var temp = new TempDir();
        var audit = new AgentAuditLog(new AgentAuditOptions { RootDirectory = temp.Path, KnownSecrets = ["super-secret-value"] });
        var registry = new ToolRegistry();
        registry.Register(ToolSchemas.Define("echo", "echo", ToolRisk.ReadOnly, ("text", "string", "text", true)), new EchoWithSecret());
        var secretText = "super-secret-value sk-ABCDEFGHIJKLMNOPQRSTUVWXYZ";
        var args = JsonDocument.Parse(JsonSerializer.Serialize(new { text = secretText, apiKey = "plain-api-value" })).RootElement;
        var call = new ToolCall("call_1", "echo", args);
        var model = new FakeModel(
            new AgentTurn(null, [call], "json_envelope", 12, 4),
            new AgentTurn("完成，结果为 echo。", Array.Empty<ToolCall>(), "json_envelope", 8, 3));
        var loop = new AgentLoop(model, registry, new ToolScheduler(registry), audit);

        var result = await loop.RunAsync("system", "让模型输出，但不要泄露 super-secret-value", default);

        Assert.NotNull(result.AuditLogPath);
        Assert.True(File.Exists(result.AuditLogPath));
        var raw = File.ReadAllText(result.AuditLogPath!);
        Assert.DoesNotContain("super-secret-value", raw);
        Assert.DoesNotContain("sk-ABCDEFGHIJKLMNOPQRSTUVWXYZ", raw);
        Assert.DoesNotContain("plain-api-value", raw);
        Assert.DoesNotContain("inline-token-123", raw);
        Assert.DoesNotContain("inline-key-456", raw);
        Assert.Contains("sk-***", raw);
        Assert.Contains("***", raw);
        var lines = raw.Split('\n', StringSplitOptions.RemoveEmptyEntries).Select(l => JsonDocument.Parse(l)).ToList();
        var types = lines.Select(d => d.RootElement.GetProperty("type").GetString()).ToArray();
        Assert.Equal(new[] { "task_started", "model_turn", "tool_result", "model_turn", "task_completed" }, types);
        Assert.All(lines, d => Assert.True(DateTimeOffset.TryParse(d.RootElement.GetProperty("timestamp").GetString(), out _)));
        var completed = lines[^1].RootElement.GetProperty("payload");
        Assert.Equal("json_envelope", completed.GetProperty("transport").GetString());
        Assert.Equal(2, completed.GetProperty("turns").GetInt32());
        Assert.Equal(1, completed.GetProperty("toolCalls").GetInt32());
        Assert.Equal(20, completed.GetProperty("promptTokens").GetInt32());
        Assert.Equal(7, completed.GetProperty("completionTokens").GetInt32());
        Assert.Contains("完成", completed.GetProperty("finalMessage").GetString());
    }

    [Fact]
    public async Task Audit_RedactsBearerAndKeyValuePatterns_AndKeepsReadableChinese()
    {
        using var temp = new TempDir();
        var audit = new AgentAuditLog(new AgentAuditOptions { RootDirectory = temp.Path });
        await using var session = await audit.StartTaskAsync("test", "调用时 token=abc123secretvalue 与 Bearer eyJhbGciOiJIUzI1NiJ9.payload");
        await session.WriteAsync("note", new { message = "Authorization: Bearer eyJabcdefghijklmnop.qwertyuiop password=hunter2 中文保持原样", nested = new { accessToken = "raw-access", cookie = "SESSDATA=xyz" } });

        var raw = File.ReadAllText(session.FilePath);
        Assert.DoesNotContain("abc123secretvalue", raw);
        Assert.DoesNotContain("eyJhbGciOiJIUzI1NiJ9.payload", raw);
        Assert.DoesNotContain("eyJabcdefghijklmnop.qwertyuiop", raw);
        Assert.DoesNotContain("hunter2", raw);
        Assert.DoesNotContain("raw-access", raw);
        Assert.DoesNotContain("SESSDATA=xyz", raw);
        Assert.Contains("中文保持原样", raw);
    }

    [Fact]
    public async Task AgentLoop_FailureStillWritesTaskFailedEvent()
    {
        using var temp = new TempDir();
        var audit = new AgentAuditLog(new AgentAuditOptions { RootDirectory = temp.Path });
        var registry = new ToolRegistry();
        var throwing = new ThrowingModel();
        var loop = new AgentLoop(throwing, registry, new ToolScheduler(registry), audit);

        await Assert.ThrowsAsync<AgentProtocolException>(() => loop.RunAsync("system", "goal", default));

        var file = Assert.Single(Directory.GetFiles(temp.Path, "*.jsonl"));
        var types = File.ReadAllLines(file).Select(l => JsonDocument.Parse(l).RootElement.GetProperty("type").GetString()).ToArray();
        Assert.Equal("task_started", types[0]);
        Assert.Equal("task_failed", types[^1]);
        Assert.Contains("model_retry", types);
        Assert.Contains("bad envelope", File.ReadAllText(file));
    }

    private sealed class ThrowingModel : IAgentModelClient
    {
        public string Transport => "fake";
        public Task<AgentTurn> CompleteAsync(IReadOnlyList<AgentMessage> messages, IReadOnlyList<ToolDefinition> tools, CancellationToken token)
            => throw new AgentProtocolException("bad envelope");
    }
}

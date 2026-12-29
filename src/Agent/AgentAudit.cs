using System.IO;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace OurSky.Agent;

internal sealed record AgentAuditOptions
{
    public bool MetadataOnly { get; init; }
    /// <summary>本地详细审计（含参数与结果摘要），仅当用户显式开启；默认关闭。</summary>
    public bool Verbose { get; init; }
    public string RootDirectory { get; init; } = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "OurSky", "AgentAudit");
    public IReadOnlyList<string> KnownSecrets { get; init; } = Array.Empty<string>();
    /// <summary>保留最近多少个审计文件；超出后删除最旧的。</summary>
    public int RetainFiles { get; init; } = 200;
    public TimeSpan RetainAge { get; init; } = TimeSpan.FromDays(14);
    /// <summary>从环境变量读取本地审计配置（OURSKY_AGENT_VERBOSE_AUDIT=1 开启详细模式）。</summary>
    public static AgentAuditOptions FromEnvironment()
    {
        var verbose = string.Equals(Environment.GetEnvironmentVariable("OURSKY_AGENT_VERBOSE_AUDIT")?.Trim(), "1", StringComparison.Ordinal);
        return new AgentAuditOptions { MetadataOnly = !verbose, Verbose = verbose };
    }
}

/// <summary>每任务一份持久 JSONL 审计（脱敏后）：调用参数、模型回合、工具结果、脚本正文/输出、指标与停止原因。不保存密钥和原始截图。</summary>
internal sealed partial class AgentAuditLog(AgentAuditOptions options)
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
    {
        Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping
    };

    private static readonly HashSet<string> SensitiveKeys = new(StringComparer.OrdinalIgnoreCase)
    {
        "apiKey", "api_key", "authorization", "password", "passwd", "secret", "clientSecret", "token",
        "accessToken", "refreshToken", "cookie", "set-cookie", "x-api-key"
    };

    public async Task<AgentAuditSession> StartTaskAsync(string kind, string goal, CancellationToken token = default)
    {
        Directory.CreateDirectory(options.RootDirectory);
        Cleanup();
        var id = $"{DateTimeOffset.Now:yyyyMMdd-HHmmss}-{Guid.NewGuid().ToString("N")[..8]}";
        var path = Path.Combine(options.RootDirectory, id + ".jsonl");
        var session = new AgentAuditSession(this, id, path);
        await session.WriteAsync("task_started", new { kind, goal }, token).ConfigureAwait(false);
        return session;
    }

    internal string Redact(string text)
    {
        if (string.IsNullOrEmpty(text)) return text;
        var result = text;
        foreach (var secret in options.KnownSecrets)
            if (!string.IsNullOrWhiteSpace(secret) && secret.Length >= 4) result = result.Replace(secret, "***", StringComparison.Ordinal);
        result = ApiKeyLike().Replace(result, "sk-***");
        result = BearerLike().Replace(result, "Bearer ***");
        result = KeyValueLike().Replace(result, m =>
            SensitiveKeys.Contains(m.Groups[1].Value) ? m.Groups[1].Value + "=***" : m.Value);
        return result;
    }

    internal void RedactNode(JsonNode? node)
    {
        if (node is JsonObject obj)
        {
            foreach (var pair in obj.ToArray())
            {
                if (SensitiveKeys.Contains(pair.Key)) { obj[pair.Key] = "***"; continue; }
                if (pair.Value is JsonValue v && v.TryGetValue<string>(out var s)) obj[pair.Key] = JsonValue.Create(Redact(s));
                else RedactNode(pair.Value);
            }
        }
        else if (node is JsonArray arr)
        {
            for (var i = 0; i < arr.Count; i++)
            {
                if (arr[i] is JsonValue v && v.TryGetValue<string>(out var s)) arr[i] = JsonValue.Create(Redact(s));
                else RedactNode(arr[i]);
            }
        }
    }

    internal string Envelope(string taskId, string type, object payload)
    {
        var node = new JsonObject
        {
            ["timestamp"] = DateTimeOffset.UtcNow.ToString("O"),
            ["taskId"] = taskId,
            ["type"] = type,
            ["payload"] = JsonSerializer.SerializeToNode(payload, Json)
        };
        if ((options.MetadataOnly || options.Verbose) && node["payload"] is JsonObject data)
        {
            // 桌面运行时的文件正文、窗口内容、语音转写与模型原文不进入持久诊断。
            if (options.Verbose)
            {
                // 详细模式：只移除目标原文，保留工具参数/结果摘要，便于本地复现失败；仍做脱敏。
                data.Remove("goal");
            }
            else
            {
                foreach (var field in new[] { "goal", "content", "data", "summary", "error", "finalMessage" })
                    data.Remove(field);
                if (data["calls"] is JsonArray calls)
                    foreach (var call in calls.OfType<JsonObject>()) call.Remove("arguments");
            }
        }
        RedactNode(node);
        return node.ToJsonString(Json);
    }

    /// <summary>按数量与时间清理旧审计文件；清理失败不影响当前任务。</summary>
    internal void Cleanup()
    {
        try
        {
            var files = new DirectoryInfo(options.RootDirectory).GetFiles("*.jsonl")
                .OrderByDescending(f => f.LastWriteTimeUtc)
                .ToList();
            var cutoff = DateTime.UtcNow - options.RetainAge;
            for (var i = 0; i < files.Count; i++)
            {
                if (i < options.RetainFiles && files[i].LastWriteTimeUtc >= cutoff) continue;
                try { files[i].Delete(); } catch { /* 被占用或权限不足时跳过 */ }
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or DirectoryNotFoundException) { }
    }

    [GeneratedRegex(@"sk-[A-Za-z0-9_\-]{12,}", RegexOptions.IgnoreCase)] private static partial Regex ApiKeyLike();
    [GeneratedRegex(@"Bearer\s+[A-Za-z0-9._\-]{12,}", RegexOptions.IgnoreCase)] private static partial Regex BearerLike();
    [GeneratedRegex(@"(?i)(api[_-]?key|token|secret|password|authorization|cookie)\s*[:=]\s*[^\s,""}&]+")] private static partial Regex KeyValueLike();
}

internal sealed class AgentAuditSession(AgentAuditLog owner, string taskId, string filePath) : IAsyncDisposable
{
    private readonly SemaphoreSlim _gate = new(1, 1);
    public string TaskId => taskId;
    public string FilePath => filePath;

    internal async Task WriteAsync(string type, object payload, CancellationToken token = default)
    {
        var line = owner.Envelope(taskId, type, payload);
        await _gate.WaitAsync(token).ConfigureAwait(false);
        try { await File.AppendAllTextAsync(filePath, line + "\n", new UTF8Encoding(false), token).ConfigureAwait(false); }
        finally { _gate.Release(); }
    }

    public ValueTask DisposeAsync()
    {
        _gate.Dispose();
        return ValueTask.CompletedTask;
    }
}

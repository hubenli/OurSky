using System.Text.Json;
using OurSky.Vision;

namespace OurSky.Agent;

/// <summary>
/// S3-A 模型侧时间线回溯：注册只读工具 recall_timeline，把「刚才某个应用里发生了什么」交给模型检索。
/// 仅返回内存时间线里的脱敏摘要，不写盘、不读回截图/音频原始数据。
/// </summary>
internal sealed class TimelineTools(TimelineMemory memory) : IToolExecutor
{
    public const string ToolName = "recall_timeline";
    public const string Env = "OURSKY_AGENT_TIMELINE_TOOL";

    /// <summary>
    /// 新开关默认关闭（与其它 S 开关一致）：设 1/true/on 才注册 recall_timeline 并把时间线摘要注入提示。
    /// 关闭时保持既有行为（不注册工具、不注入摘要）。
    /// </summary>
    public static bool Enabled
    {
        get
        {
            var raw = Environment.GetEnvironmentVariable(Env)?.Trim();
            return raw is "1" or "true" or "TRUE" or "on" or "ON" or "yes";
        }
    }

    public void Register(ToolRegistry registry)
    {
        registry.Register(new ToolDefinition(ToolName,
            "从本次会话的时间线记忆里检索最近的操作/观察摘要（跨应用、仅内存）。可按应用名与关键词过滤；用于回答「刚才那个表格里的数」「之前画了什么」这类回溯。返回时间、应用与摘要文本。",
            ToolRisk.ReadOnly), this);
    }

    public Task<ToolExecution> ExecuteAsync(ToolCall call, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        var args = call.Arguments;
        string? Get(string name) =>
            args.ValueKind == JsonValueKind.Object && args.TryGetProperty(name, out var p) && p.ValueKind == JsonValueKind.String
                ? p.GetString() : null;
        var app = Get("app");
        var query = Get("query");
        var count = args.ValueKind == JsonValueKind.Object && args.TryGetProperty("count", out var c) &&
                    c.ValueKind == JsonValueKind.Number && c.TryGetInt32(out var n)
            ? Math.Clamp(n, 1, 100) : 20;

        IReadOnlyList<TimelineMemory.MemoryEntry> entries;
        if (!string.IsNullOrWhiteSpace(app)) entries = memory.ByApp(app, count);
        else if (!string.IsNullOrWhiteSpace(query)) entries = memory.Search(query, max: count);
        else entries = memory.Recent(count);

        var summary = entries.Count == 0
            ? "时间线里没有符合条件的记录。"
            : $"时间线找到 {entries.Count} 条记录。";
        return Task.FromResult(FileToolJson.Ok(summary, new
        {
            count = entries.Count,
            entries = entries.Select(e => new
            {
                at = e.At.ToString("O"),
                app = e.App,
                summary = e.Summary,
                frameId = e.FrameId,
                sourceId = e.SourceId,
                kind = e.Kind
            }).ToArray()
        }));
    }
}

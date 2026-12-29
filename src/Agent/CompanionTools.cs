using System.Text.Json;

namespace OurSky.Agent;

/// <summary>主窗口提供给工具引擎的陪同能力：标注、清除、字幕和切换观察屏幕。</summary>
internal interface ICompanionHost
{
    Task<ToolExecution> MarkScreenAsync(JsonElement arguments, CancellationToken token);
    Task<ToolExecution> ClearMarksAsync(string scope, CancellationToken token);
    Task<ToolExecution> SetCaptionAsync(string action, CancellationToken token);
    Task<ToolExecution> LookAtScreenAsync(string target, CancellationToken token);
}

internal sealed class CompanionHub
{
    public ICompanionHost? Host { get; set; }
}

/// <summary>模型可调用的陪同工具。实际显示由主窗口完成。</summary>
internal sealed class CompanionTools(CompanionHub hub) : IToolExecutor
{
    public void Register(ToolRegistry registry)
    {
        registry.Register(ToolSchemas.Define("mark_screen",
            "在当前观察的屏幕上画标注。marks 是 JSON 数组字符串，每项 {shape: rectangle|circle|arrow|note, x, y, width, height, label}，坐标为 see_screen 截图的 0..1000 归一化坐标，框住目标。circle 画红圈，arrow 画指向该框的红色箭头，note 画便签（框内放说明文字）。不会点击或修改屏幕内容。",
            ToolRisk.ReadOnly, ("marks", "string", "JSON 数组字符串", true)), this);
        registry.Register(ToolSchemas.Define("clear_marks",
            "清除屏幕标注。scope 为 all 时清除所有屏幕上的标注，为 current 时只清除当前观察屏幕上的标注。",
            ToolRisk.ReadOnly, ("scope", "string", "all 或 current，默认 all", false)), this);
        registry.Register(ToolSchemas.Define("set_caption",
            "调整字幕。action 为 larger、smaller、follow_cursor、below_bar、center 或 bottom。",
            ToolRisk.ReadOnly, ("action", "string", "larger/smaller/follow_cursor/below_bar/center/bottom", true)), this);
        registry.Register(ToolSchemas.Define("look_at_screen",
            "切换观察的屏幕。target 为 above、below、left、right、other、previous 或 primary。previous 回到刚刚观察的屏幕。切换后 see_screen 查看该屏幕。",
            ToolRisk.ReadOnly, ("target", "string", "above/below/left/right/other/previous/primary", true)), this);
    }

    public async Task<ToolExecution> ExecuteAsync(ToolCall call, CancellationToken token)
    {
        if (hub.Host is not { } host) return new(ToolOutcome.Failed, "主窗口尚未就绪，不能显示标注或字幕。");
        string? Optional(string name) => call.Arguments.TryGetProperty(name, out var p) && p.ValueKind == JsonValueKind.String ? p.GetString() : null;
        try
        {
            switch (call.Name.ToLowerInvariant())
            {
                case "mark_screen":
                    return await host.MarkScreenAsync(call.Arguments, token);
                case "clear_marks":
                    return await host.ClearMarksAsync(Optional("scope") ?? "all", token);
                case "set_caption":
                    var action = Optional("action");
                    return string.IsNullOrWhiteSpace(action)
                        ? new(ToolOutcome.Failed, "缺少 action。")
                        : await host.SetCaptionAsync(action.Trim().ToLowerInvariant(), token);
                case "look_at_screen":
                    var target = Optional("target");
                    return string.IsNullOrWhiteSpace(target)
                        ? new(ToolOutcome.Failed, "缺少 target。")
                        : await host.LookAtScreenAsync(target.Trim().ToLowerInvariant(), token);
                default:
                    return new(ToolOutcome.Failed, "未知陪同工具。");
            }
        }
        catch (OperationCanceledException) { throw; }
        catch (Exception ex) { return new(ToolOutcome.Failed, "陪同工具失败：" + ex.Message); }
    }
}

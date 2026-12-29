namespace OurSky.Agent;

using System.Text.Json;

/// <summary>
/// S1-E：工具派发前的落点提示外观。纯描述、无 UI 依赖，便于测试。
/// 真机由 `AnnotationOverlayWindow` 绘制；测试可注入 `IAgentPointerSink` 断言顺序。
/// </summary>
internal static class AgentPointerHints
{
    public static AgentPointerHint? Describe(ToolCall call)
    {
        var args = call.Arguments;
        if (args.ValueKind != JsonValueKind.Object) return null;

        int IntArg(string name, out bool ok)
        {
            ok = args.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.Number && v.TryGetInt32(out _);
            return ok ? args.GetProperty(name).GetInt32() : 0;
        }
        string StrArg(string name)
            => args.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() ?? "" : "";

        switch (call.Name.ToLowerInvariant())
        {
            case "click_point":
            {
                var x = IntArg("x", out var okx); var y = IntArg("y", out var oky);
                if (!okx || !oky || x is < 0 or > 1000 || y is < 0 or > 1000) return null;
                var button = StrArg("button");
                var label = button switch
                {
                    "right" => "即将右键点击",
                    "double" => "即将双击",
                    _ => "即将点击"
                };
                return new AgentPointerHint(x, y, call.Name, label);
            }
            case "drag":
            {
                var x1 = IntArg("x1", out var o1); var y1 = IntArg("y1", out var o2);
                var x2 = IntArg("x2", out var o3); var y2 = IntArg("y2", out var o4);
                if (!(o1 && o2 && o3 && o4)) return null;
                return new AgentPointerHint(x1, y1, call.Name, "即将拖动", x2, y2, IsTrajectory: true);
            }
            case "mouse_strokes":
                return new AgentPointerHint(0, 0, call.Name, "即将在画布上落笔", IsTrajectory: true);
            case "scroll":
            {
                var x = IntArg("x", out var ox); var y = IntArg("y", out var oy);
                if (!ox || !oy) return null;
                return new AgentPointerHint(x, y, call.Name, "即将滚动");
            }
            case "click_control":
            {
                var name = StrArg("name");
                if (string.IsNullOrWhiteSpace(name)) return null;
                return new AgentPointerHint(-1, -1, call.Name, $"即将点击控件「{Shorten(name)}」");
            }
            default:
                return null;
        }
    }

    private static string Shorten(string text) => text.Length <= 18 ? text : text[..18] + "…";
}

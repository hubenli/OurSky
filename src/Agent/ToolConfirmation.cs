using System.Text;
using System.Text.Json;

namespace OurSky.Agent;

/// <summary>
/// 把工具调用翻译成面向用户的确认摘要（动作、目标、内容、后果），原始 JSON 折叠为"查看参数"。
/// 确认卡不再直接展示原始 JSON（O-05）。
/// </summary>
internal static class ToolConfirmation
{
    private static readonly HashSet<string> SensitiveArgumentNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "apiKey", "api_key", "token", "password", "secret", "authorization", "cookie"
    };

    public static string Describe(ToolCall call)
    {
        var sb = new StringBuilder();
        sb.AppendLine($"动作：{DescribeAction(call.Name)}（{call.Name}）");
        var args = call.Arguments;
        if (args.ValueKind == JsonValueKind.Object)
        {
            var detail = new List<string>();
            foreach (var property in args.EnumerateObject())
            {
                if (SensitiveArgumentNames.Contains(property.Name)) { detail.Add($"{property.Name}=***"); continue; }
                var value = property.Value.ValueKind == JsonValueKind.String
                    ? property.Value.GetString()!
                    : property.Value.GetRawText();
                if (value.Length > 200) value = value[..200] + "…";
                detail.Add($"{property.Name}={value}");
            }
            if (detail.Count > 0) sb.AppendLine("参数：" + string.Join("；", detail));
        }
        sb.AppendLine($"工具名：{call.Name}");
        sb.AppendLine("后果：需要你点击确认后才会执行；执行期间可随时 Esc 停止。");
        return sb.ToString().TrimEnd();
    }

    private static string DescribeAction(string toolName) => toolName.ToLowerInvariant() switch
    {
        "click_control" => "点击界面控件",
        "click_point" => "在指定位置点击鼠标",
        "drag" => "在画面上按住鼠标拖动",
        "scroll" => "滚动鼠标滚轮",
        "type_text" => "向当前输入框键入文字",
        "press_hotkey" => "发送键盘快捷键",
        "open_app" => "启动或切换应用",
        "open_url" => "在浏览器打开网址",
        "open_folder" => "打开文件夹",
        "window_state" => "调整窗口状态",
        "write_new_file" => "新建文件",
        "replace_text" => "修改已有文件内容",
        "run_python" => "运行 Python 脚本",
        "run_node" => "运行 Node 脚本",
        "browser_click" => "点击网页元素",
        "browser_type" => "向网页输入框填入文字",
        "browser_open" => "打开网页",
        "browser_search" => "搜索网页",
        "draw_picture" => "生成图片",
        "mouse_strokes" => "在画图里手绘笔画",
        "mark_screen" => "在屏幕上画标注",
        "clear_marks" => "清除屏幕标注",
        "set_caption" => "调整字幕",
        "look_at_screen" => "切换观察的屏幕",
        "see_screen" => "查看当前屏幕",
        "get_ui_snapshot" => "读取当前窗口控件",
        "list_windows" => "列出窗口",
        _ => "执行操作"
    };
}

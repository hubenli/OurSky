namespace OurSky.Agent;

/// <summary>
/// 普通桌面任务优先操控电脑。脚本只留给用户明确要求脚本，或计算、数据处理这类请求。
/// 桌面任务里模型若调用 run_python/run_node，执行前拦截，脚本不会运行。
/// </summary>
internal static class ScriptUsePolicy
{
    public static bool IsScriptTool(string name)
        => name.Equals("run_python", StringComparison.OrdinalIgnoreCase)
        || name.Equals("run_node", StringComparison.OrdinalIgnoreCase);

    public static bool AllowsScript(string goal)
    {
        if (string.IsNullOrWhiteSpace(goal)) return true;
        if (ExplicitlyAsksForScript(goal)) return true;
        if (LooksLikeDesktopControl(goal)) return false;
        return true;
    }

    public const string BlockMessage =
        "这个任务应优先直接操控电脑，脚本没有执行。请改用 open_app、get_ui_snapshot、click_control、click_point、type_text、press_hotkey、see_screen、open_url、window_state 等桌面工具完成，不要用 run_python 或 run_node 代替操作界面。只有用户明确要求脚本，或任务是计算、数据处理时，才使用脚本。";

    private static bool ExplicitlyAsksForScript(string goal)
    {
        // 只认可肯定子句里的脚本请求；"不要用脚本"不算（与 TextIntent 共用子句/否定规则）。
        return TextIntent.HasAffirmative(goal, "脚本", "python", "node", "javascript", "运行代码", "写代码", "用代码");
    }

    private static bool LooksLikeDesktopControl(string goal)
    {
        string[] words =
        [
            "打开", "启动", "切换", "点击", "双击", "输入", "键入", "按下", "拖动", "滚动",
            "最大化", "最小化", "还原", "关闭窗口", "关闭页面", "画", "绘制", "标注",
            "记事本", "画图", "浏览器", "计算器", "资源管理器", "微信", "剪映",
            "窗口", "桌面", "屏幕", "鼠标", "游戏", "棋", "牌", "麻将", "斗地主", "扫雷",
            "关卡", "菜单", "按钮", "控件", "界面", "图标", "聊天", "消息", "网页", "应用"
        ];
        return TextIntent.HasAffirmative(goal, words);
    }
}

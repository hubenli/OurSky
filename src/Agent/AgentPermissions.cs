namespace OurSky.Agent;

/// <summary>工具能力分类（P2-B3 / R-08）：模型可调用的工具先归属一种能力，再按授权清单放行。</summary>
internal enum AgentCapability
{
    Observe,
    Input,
    App,
    FileRead,
    FileWrite,
    Script,
    Browser,
    Drawing,
    Companion
}

/// <summary>S2-C 交互模式（对标 Freefall/Open Skydive 的模式分离）：默认 Full 保持既有行为。</summary>
internal enum AgentInteractionMode
{
    /// <summary>完全权限：所有动作（含发送/删除/保存等关键副作用）直接执行，不再请求人工确认（默认）。</summary>
    Full,
    /// <summary>每一步状态变更都要界面确认（Ask always）。</summary>
    AskAlways,
    /// <summary>指南模式：只观察、只标注、只读文件，不派发任何会改变状态的动作。</summary>
    Guide
}

/// <summary>
/// 权限策略。默认保持旧的「完全权限」行为（不做能力拦截），只在显式设置
/// OURSKY_AGENT_PERMISSION_MODE=capability 时启用能力分级。启用后只有 OURSKY_AGENT_CAPABILITIES
/// 中列出的能力对应工具会被派发，未列出的能力对应工具统一返回 Denied；未登记能力的未知工具一律拒绝（fail-closed）。
/// S2-C：OURSKY_AGENT_MODE=full|ask|guide 控制交互模式，默认 full。
/// 目录/应用级白名单仍由 FileTools/GuiTools 自身约束。
/// </summary>
internal sealed class AgentPermissionPolicy
{
    public const string ModeEnv = "OURSKY_AGENT_PERMISSION_MODE";
    public const string CapabilityEnv = "OURSKY_AGENT_CAPABILITIES";
    public const string InteractionEnv = "OURSKY_AGENT_MODE";

    /// <summary>false = 旧行为：完全权限（仅保留风险确认与工具内约束）。</summary>
    public bool CapabilityMode { get; init; }

    public IReadOnlySet<AgentCapability> Granted { get; init; } = Enum.GetValues<AgentCapability>().ToHashSet();

    /// <summary>S2-C 交互模式；默认 Full。</summary>
    public AgentInteractionMode Mode { get; init; } = AgentInteractionMode.Full;

    public static AgentPermissionPolicy Full { get; } = new() { CapabilityMode = false };

    public static AgentPermissionPolicy FromEnvironment()
    {
        var interactionMode = ParseInteractionMode(Environment.GetEnvironmentVariable(InteractionEnv));
        var permissionMode = Environment.GetEnvironmentVariable(ModeEnv)?.Trim();
        if (!string.Equals(permissionMode, "capability", StringComparison.OrdinalIgnoreCase))
            return new AgentPermissionPolicy { Mode = interactionMode };
        var raw = Environment.GetEnvironmentVariable(CapabilityEnv) ?? "";
        var granted = new HashSet<AgentCapability>();
        foreach (var token in raw.Split([',', ';', '，', '；', ' ', '\t'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
            if (TryParseCapability(token, out var capability)) granted.Add(capability);
        return new AgentPermissionPolicy { CapabilityMode = true, Granted = granted, Mode = interactionMode };
    }

    public static AgentInteractionMode ParseInteractionMode(string? text)
    {
        var key = (text ?? "").Trim().ToLowerInvariant().Replace("-", "").Replace("_", "").Replace(" ", "");
        return key switch
        {
            "ask" or "askalways" or "always" or "confirm" or "每步确认" => AgentInteractionMode.AskAlways,
            "guide" or "指南" or "指导" => AgentInteractionMode.Guide,
            _ => AgentInteractionMode.Full
        };
    }

    public static bool TryParseCapability(string text, out AgentCapability capability)
    {
        var key = new string(text.Where(c => c is not '-' and not '_').ToArray()).Trim().ToLowerInvariant();
        switch (key)
        {
            case "observe": case "观察": capability = AgentCapability.Observe; return true;
            case "input": case "输入": capability = AgentCapability.Input; return true;
            case "app": case "应用": capability = AgentCapability.App; return true;
            case "fileread": case "读文件": case "文件读": capability = AgentCapability.FileRead; return true;
            case "filewrite": case "写文件": case "文件写": capability = AgentCapability.FileWrite; return true;
            case "script": case "脚本": capability = AgentCapability.Script; return true;
            case "browser": case "浏览器": capability = AgentCapability.Browser; return true;
            case "drawing": case "绘图": capability = AgentCapability.Drawing; return true;
            case "companion": case "陪同": capability = AgentCapability.Companion; return true;
            default: capability = default; return false;
        }
    }

    public static string Describe(AgentCapability capability) => capability switch
    {
        AgentCapability.Observe => "观察",
        AgentCapability.Input => "输入",
        AgentCapability.App => "应用",
        AgentCapability.FileRead => "读文件",
        AgentCapability.FileWrite => "写文件",
        AgentCapability.Script => "脚本",
        AgentCapability.Browser => "浏览器",
        AgentCapability.Drawing => "绘图",
        AgentCapability.Companion => "陪同",
        _ => capability.ToString()
    };

    /// <summary>工具名 → 能力；未登记的工具返回 null（能力模式下将被拒绝）。</summary>
    public static AgentCapability? CapabilityOf(string toolName) => toolName.ToLowerInvariant() switch
    {
        "list_windows" or "get_ui_snapshot" or "find_apps" or "see_screen" or "recall_timeline" => AgentCapability.Observe,
        "type_text" or "press_hotkey" or "click_control" or "click_point" or "drag" or "scroll" => AgentCapability.Input,
        "open_app" or "open_url" or "open_folder" or "window_state" => AgentCapability.App,
        "list_dir" or "search_files" or "read_file" => AgentCapability.FileRead,
        "write_new_file" or "replace_text" => AgentCapability.FileWrite,
        "run_python" or "run_node" => AgentCapability.Script,
        "browser_open" or "browser_search" or "browser_read_page" or "browser_click" or "browser_type" => AgentCapability.Browser,
        "draw_picture" or "mouse_strokes" => AgentCapability.Drawing,
        "mark_screen" or "clear_marks" or "set_caption" or "look_at_screen" => AgentCapability.Companion,
        _ => null
    };

    /// <summary>工具是否允许派发；拒绝时 blockedBy 为能力名或「未登记能力」。</summary>
    public bool IsAllowed(string toolName, out string blockedBy)
    {
        if (Mode == AgentInteractionMode.Guide)
        {
            var guideCapability = CapabilityOf(toolName);
            if (guideCapability is not (AgentCapability.Observe or AgentCapability.Companion or AgentCapability.FileRead))
            {
                blockedBy = "指南模式（只观察、只标注）";
                return false;
            }
        }
        if (!CapabilityMode) { blockedBy = ""; return true; }
        if (CapabilityOf(toolName) is not { } capability) { blockedBy = "未登记能力"; return false; }
        if (Granted.Contains(capability)) { blockedBy = ""; return true; }
        blockedBy = Describe(capability);
        return false;
    }

    /// <summary>
    /// 2026-12-28 用户要求：完全权限下任何关键步骤（含不可逆副作用与快决策升级）直接放行，
    /// 不再调用界面确认回调；AskAlways/其它模式沿用调用方回调，未提供回调时 fail-closed。
    /// </summary>
    public static Func<ToolCall, CancellationToken, Task<bool>> ResolveConfirmation(
        AgentInteractionMode mode, Func<ToolCall, CancellationToken, Task<bool>>? uiConfirm)
    {
        if (mode == AgentInteractionMode.Full) return static (_, _) => Task.FromResult(true);
        if (uiConfirm is not null) return uiConfirm;
        return static (_, _) => Task.FromResult(false);
    }
}

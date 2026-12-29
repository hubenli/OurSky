namespace OurSky.Agent;

/// <summary>
/// 虚拟指针与动作落点提示（S1-E）：动作真正派发前，在可点击穿透的标注层上显示
/// 即将操作的位置（十字/轨迹/控件名），动作返回后清除。纯视觉反馈，不参与命中测试、不拦截输入。
/// 默认关闭；设置 OURSKEY/OURSKY_AGENT_POINTER_FEEDBACK=1 时启用。
/// </summary>
public sealed record AgentPointerHint(
    int NormalizedX,
    int NormalizedY,
    string Tool,
    string Label,
    int EndX = -1,
    int EndY = -1,
    bool IsTrajectory = false);

internal static class AgentPointerFeedback
{
    public const string Env = "OURSKY_AGENT_POINTER_FEEDBACK";

    public static bool Enabled
    {
        get
        {
            var raw = Environment.GetEnvironmentVariable(Env)?.Trim();
            return raw is "1" or "true" or "TRUE" or "on" or "ON" or "yes";
        }
    }
}


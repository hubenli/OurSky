using System.Windows.Media.Animation;

namespace OurSky.Desktop;

/// <summary>
/// 视觉细节（docs/18）：S1-E 落点提示的淡入动效参数（纯数据，便于单测）。
/// 只作用于落点提示层；S1-E 提示开关仍默认关闭（OURSKY_AGENT_POINTER_FEEDBACK）。
/// </summary>
internal static class PointerHintMotion
{
    public const int FadeInMs = 160;

    public static DoubleAnimation FadeIn() => new(0, 1, TimeSpan.FromMilliseconds(FadeInMs));
}

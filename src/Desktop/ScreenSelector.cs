using OurSky.Capture;
using OurSky.Sessions;

namespace OurSky.Desktop;

internal enum ScreenDirection { Above, Below, Left, Right, Other, Primary }

/// <summary>按口语方位在显示器之间选择观察目标。纯几何计算，便于测试。</summary>
internal static class ScreenSelector
{
    public static DisplayGeometry? Pick(IReadOnlyList<DisplayGeometry> displays, SourceId? current, ScreenDirection direction)
    {
        if (displays.Count == 0) return null;
        if (direction == ScreenDirection.Primary)
            return displays.FirstOrDefault(d => d.IsPrimary) ?? displays[0];
        var from = displays.FirstOrDefault(d => current is { } id && d.Id.Value == id.Value)
            ?? displays.FirstOrDefault(d => d.IsPrimary) ?? displays[0];
        var (cx, cy) = Center(from);
        var others = displays.Where(d => d.Id.Value != from.Id.Value);
        var candidates = direction switch
        {
            ScreenDirection.Above => others.Where(d => Center(d).Y < cy - 1),
            ScreenDirection.Below => others.Where(d => Center(d).Y > cy + 1),
            ScreenDirection.Left => others.Where(d => Center(d).X < cx - 1),
            ScreenDirection.Right => others.Where(d => Center(d).X > cx + 1),
            _ => others
        };
        return candidates
            .OrderBy(d => Math.Pow(Center(d).X - cx, 2) + Math.Pow(Center(d).Y - cy, 2))
            .FirstOrDefault();
    }

    private static (double X, double Y) Center(DisplayGeometry d) => (d.Left + d.Width / 2.0, d.Top + d.Height / 2.0);

    public static string Describe(ScreenDirection direction) => direction switch
    {
        ScreenDirection.Above => "上面",
        ScreenDirection.Below => "下面",
        ScreenDirection.Left => "左边",
        ScreenDirection.Right => "右边",
        ScreenDirection.Primary => "主",
        _ => "另一块"
    };
}

internal enum CaptionPlacement { BelowBar, FollowCursor, Center, Bottom }

/// <summary>字幕字号档位与位置。默认字号 15，位置在主浮条下方。</summary>
internal sealed class CaptionSettings
{
    public static readonly double[] Sizes = [12, 15, 18, 22, 28, 34];
    private int _index = 1;

    public CaptionSettings() { }

    /// <summary>从持久化配置恢复（字号档位夹在合法范围；非法值回退默认）。</summary>
    internal CaptionSettings(int fontIndex, CaptionPlacement placement)
    {
        _index = Math.Clamp(fontIndex, 0, Sizes.Length - 1);
        Placement = placement;
    }

    public double FontSize => Sizes[_index];
    internal int FontIndex => _index;
    public CaptionPlacement Placement { get; private set; } = CaptionPlacement.BelowBar;

    /// <summary>调大一档。已是最大时返回 false。</summary>
    public bool Larger()
    {
        if (_index >= Sizes.Length - 1) return false;
        _index++;
        return true;
    }

    /// <summary>调小一档。已是最小时返回 false。</summary>
    public bool Smaller()
    {
        if (_index <= 0) return false;
        _index--;
        return true;
    }

    public void Place(CaptionPlacement placement) => Placement = placement;
}

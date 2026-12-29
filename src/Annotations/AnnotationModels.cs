namespace OurSky.Annotations;

using OurSky.Sessions;

public enum AnnotationCoordinateUnit
{
    /// <summary>相对模型输入图像像素。</summary>
    ImagePixels = 0,
    /// <summary>桌面物理像素。</summary>
    DesktopPhysicalPixels = 1,
    /// <summary>WPF 设备无关单位。</summary>
    WpfDip = 2
}

/// <summary>标注外形。默认矩形框，另有圈选和箭头。</summary>
public enum AnnotationShape
{
    Rectangle = 0,
    Circle = 1,
    Arrow = 2,
    /// <summary>U-1：便签标注（在目标区域显示一个带文字的便签框）。</summary>
    Note = 3
}

public sealed record AnnotationRect(
    string TargetDescription,
    string Label,
    double X,
    double Y,
    double Width,
    double Height,
    AnnotationCoordinateUnit Unit)
{
    /// <summary>外形。矩形、圈选或箭头。</summary>
    public AnnotationShape Shape { get; init; } = AnnotationShape.Rectangle;

    /// <summary>
    /// 箭头尖端。为空时 (X,Y) 是箭尾，尖端在目标框的左上角外侧，指向目标框。
    /// 与 X/Y 使用同一坐标单位。
    /// </summary>
    public double? EndX { get; init; }
    public double? EndY { get; init; }
}

public sealed record AnnotationSet(
    SessionId SessionId,
    TurnId TurnId,
    SourceId SourceId,
    long FrameId,
    IReadOnlyList<AnnotationRect> Rectangles);

/// <summary>按用户说法决定标注外形：提到箭头用箭头，提到圈用圈选，否则保持矩形框。</summary>
public static class AnnotationShapes
{
    public static AnnotationShape FromRequest(string? text)
    {
        if (string.IsNullOrEmpty(text)) return AnnotationShape.Rectangle;
        if (text.Contains("箭头", StringComparison.Ordinal)) return AnnotationShape.Arrow;
        if (text.Contains('圈')) return AnnotationShape.Circle;
        if (text.Contains("便签", StringComparison.Ordinal) || text.Contains("贴纸", StringComparison.Ordinal)
            || text.Contains("备注", StringComparison.Ordinal)) return AnnotationShape.Note;
        return AnnotationShape.Rectangle;
    }

    public static IReadOnlyList<AnnotationRect> Apply(IReadOnlyList<AnnotationRect> marks, AnnotationShape shape)
        => shape == AnnotationShape.Rectangle ? marks : marks.Select(m => m with { Shape = shape }).ToArray();

    public static string Describe(AnnotationShape shape) => shape switch
    {
        AnnotationShape.Circle => "圈",
        AnnotationShape.Arrow => "箭头",
        AnnotationShape.Note => "便签",
        _ => "框"
    };
}

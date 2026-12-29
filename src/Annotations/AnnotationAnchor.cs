using OurSky.Capture;
using OurSky.Sessions;

namespace OurSky.Annotations;

/// <summary>标注只保留目标区域的校验值。桌面其他区域的刷新不应抹去仍有效的文字框。</summary>
internal sealed class AnnotationAnchor(AnnotationAnchor.CaptureFrameMetadata origin, IReadOnlyList<AnnotationRect> regions, int? fingerprint)
{
    internal readonly record struct CaptureFrameMetadata(SourceId Source, string Version, int Width, int Height,
        CoordinateTransform Transform)
    {
        public static CaptureFrameMetadata From(CaptureFrame frame) =>
            new(frame.SourceId, frame.SourceVersion, frame.PixelWidth, frame.PixelHeight, frame.Transform);
    }

    public static AnnotationAnchor Create(CaptureFrame frame, IReadOnlyList<AnnotationRect> regions)
        => new(CaptureFrameMetadata.From(frame), regions, Fingerprint(frame, regions));

    public bool Matches(CaptureFrame frame) => origin == CaptureFrameMetadata.From(frame)
        && fingerprint is not null && fingerprint == Fingerprint(frame, regions);

    private static int? Fingerprint(CaptureFrame frame, IReadOnlyList<AnnotationRect> regions)
    {
        if (frame.BgraPixels.Length != (long)frame.PixelWidth * frame.PixelHeight * 4) return null;
        var hash = new HashCode();
        long remaining = 2_500_000;
        foreach (var region in regions)
        {
            if (region.Unit != AnnotationCoordinateUnit.ImagePixels || region.Width <= 0 || region.Height <= 0)
                return null;
            var x = (int)Math.Clamp(Math.Floor(region.X), 0, frame.PixelWidth);
            var y = (int)Math.Clamp(Math.Floor(region.Y), 0, frame.PixelHeight);
            var right = (int)Math.Clamp(Math.Ceiling(region.X + region.Width), 0, frame.PixelWidth);
            var bottom = (int)Math.Clamp(Math.Ceiling(region.Y + region.Height), 0, frame.PixelHeight);
            if (x < 0 || y < 0 || x >= right || y >= bottom) return null;
            remaining -= (long)(right - x) * (bottom - y);
            if (remaining < 0) return null;
            for (; y < bottom; y++)
                hash.AddBytes(frame.BgraPixels.Span.Slice(4 * (y * frame.PixelWidth + x), 4 * (right - x)));
        }
        return hash.ToHashCode();
    }
}

namespace OurSky.Capture;

using OurSky.Sessions;

public sealed record CaptureFrame(
    long FrameId,
    DateTimeOffset CapturedAt,
    string SourceVersion,
    SourceId SourceId,
    int PixelWidth,
    int PixelHeight,
    CoordinateTransform Transform,
    ReadOnlyMemory<byte> BgraPixels);

/// <summary>截图几何到桌面物理坐标、再到 WPF 单位的变换参数。</summary>
public sealed record CoordinateTransform(
    double ScaleX,
    double ScaleY,
    double CropOriginX,
    double CropOriginY,
    double DesktopOriginX,
    double DesktopOriginY,
    double DpiScaleX,
    double DpiScaleY)
{
    public static CoordinateTransform Identity { get; } = new(1, 1, 0, 0, 0, 0, 1, 1);
}

public sealed record ChangedRegion(int X, int Y, int Width, int Height);

public sealed record CaptureStats(
    long FramesCaptured,
    long FramesPublished,
    long ChangesDetected,
    long ChangesCoalesced,
    long FramesDiscardedStale);

public enum CaptureFailureReason
{
    None = 0,
    NotSupported = 1,
    SourceClosed = 2,
    AccessDenied = 3,
    DeviceLost = 4,
    Cancelled = 5,
    Unknown = 6,
    SessionLocked = 7,
    SourceMinimized = 8,
    EmptyOrInvalid = 9
}

/// <summary>显示器几何（物理像素），供坐标验收表使用。</summary>
public sealed record DisplayGeometry(
    SourceId Id,
    string DisplayName,
    int Left,
    int Top,
    int Width,
    int Height,
    bool IsPrimary,
    double DpiScaleX,
    double DpiScaleY);

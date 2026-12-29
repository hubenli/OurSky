namespace OurSky.Capture;

using OurSky.Annotations;

/// <summary>模型输入图 ↔ 桌面物理像素 ↔ WPF DIP（T2.3）。</summary>
public static class CoordinateMapper
{
    public static (double X, double Y) ImageToDesktopPhysical(double imageX, double imageY, CoordinateTransform t)
    {
        var x = t.DesktopOriginX + t.CropOriginX + imageX / (t.ScaleX == 0 ? 1 : t.ScaleX);
        var y = t.DesktopOriginY + t.CropOriginY + imageY / (t.ScaleY == 0 ? 1 : t.ScaleY);
        return (x, y);
    }

    public static (double X, double Y) DesktopPhysicalToImage(double desktopX, double desktopY, CoordinateTransform t)
    {
        var x = (desktopX - t.DesktopOriginX - t.CropOriginX) * t.ScaleX;
        var y = (desktopY - t.DesktopOriginY - t.CropOriginY) * t.ScaleY;
        return (x, y);
    }

    public static (double X, double Y) DesktopPhysicalToWpfDip(double desktopX, double desktopY, CoordinateTransform t)
    {
        var dpiX = t.DpiScaleX == 0 ? 1 : t.DpiScaleX;
        var dpiY = t.DpiScaleY == 0 ? 1 : t.DpiScaleY;
        return (desktopX / dpiX, desktopY / dpiY);
    }

    public static (double X, double Y) WpfDipToDesktopPhysical(double dipX, double dipY, CoordinateTransform t)
    {
        return (dipX * (t.DpiScaleX == 0 ? 1 : t.DpiScaleX), dipY * (t.DpiScaleY == 0 ? 1 : t.DpiScaleY));
    }

    /// <summary>
    /// 将内容矩形等比装入模型画布并补边（letterbox），生成可反算的变换。
    /// CropOrigin 为内容像素空间中的补边折算量（可为负）。
    /// </summary>
    public static CoordinateTransform FromLetterbox(
        int contentWidth,
        int contentHeight,
        int modelWidth,
        int modelHeight,
        double desktopOriginX,
        double desktopOriginY,
        double dpiScaleX,
        double dpiScaleY)
    {
        if (contentWidth <= 0 || contentHeight <= 0 || modelWidth <= 0 || modelHeight <= 0)
        {
            return new CoordinateTransform(1, 1, 0, 0, desktopOriginX, desktopOriginY, dpiScaleX, dpiScaleY);
        }

        var scale = Math.Min((double)modelWidth / contentWidth, (double)modelHeight / contentHeight);
        var scaledW = contentWidth * scale;
        var scaledH = contentHeight * scale;
        var padX = (modelWidth - scaledW) / 2.0;
        var padY = (modelHeight - scaledH) / 2.0;
        // image = (desktop - origin - crop) * scale  =>  crop = -pad/scale
        var cropX = -padX / scale;
        var cropY = -padY / scale;
        return new CoordinateTransform(scale, scale, cropX, cropY, desktopOriginX, desktopOriginY, dpiScaleX, dpiScaleY);
    }

    public static AnnotationRect ToWpfDip(AnnotationRect rect, CoordinateTransform t)
    {
        return rect.Unit switch
        {
            AnnotationCoordinateUnit.WpfDip => rect,
            AnnotationCoordinateUnit.DesktopPhysicalPixels => MapRect(rect, p => DesktopPhysicalToWpfDip(p.X, p.Y, t)),
            AnnotationCoordinateUnit.ImagePixels => MapRect(rect, p =>
            {
                var desk = ImageToDesktopPhysical(p.X, p.Y, t);
                return DesktopPhysicalToWpfDip(desk.X, desk.Y, t);
            }),
            _ => rect
        };
    }

    private static AnnotationRect MapRect(AnnotationRect rect, Func<(double X, double Y), (double X, double Y)> mapPoint)
    {
        var tl = mapPoint((rect.X, rect.Y));
        var br = mapPoint((rect.X + rect.Width, rect.Y + rect.Height));
        return rect with
        {
            X = tl.X,
            Y = tl.Y,
            Width = Math.Max(1, br.X - tl.X),
            Height = Math.Max(1, br.Y - tl.Y),
            Unit = AnnotationCoordinateUnit.WpfDip
        };
    }
}

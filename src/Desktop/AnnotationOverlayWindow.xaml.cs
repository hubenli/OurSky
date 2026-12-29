using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Shapes;
using System.Windows.Threading;
using OurSky.Annotations;
using OurSky.Agent;
using OurSky.Capture;
using OurSky.Sessions;

namespace OurSky.Desktop;

/// <summary>不抢焦点、点击穿透的标注层（C1.2 / T2.3）。可同时保留多块屏幕上的标注。</summary>
public partial class AnnotationOverlayWindow : Window, IAnnotationOverlay
{
    private static readonly Brush[] Accents =
    [
        ColorBrush(0x6D, 0xD6, 0xFF),
        ColorBrush(0x75, 0xE6, 0xB4),
        ColorBrush(0xFF, 0xCF, 0x7B),
        ColorBrush(0xCD, 0xAB, 0xFF),
        ColorBrush(0xFF, 0x9B, 0xAE)
    ];
    private static readonly Brush LabelBackground = ColorBrush(0x17, 0x21, 0x31);
    private static readonly Brush MarkRed = ColorBrush(0xFF, 0x3B, 0x30);

    private AnnotationSet? _current;
    private IReadOnlyList<AnnotationLayer> _layers = [];
    private CoordinateTransform _transform = CoordinateTransform.Identity;
    private UIElement? _pointerHint;
    private List<UIElement> _pointerHintElements = [];
    private DispatcherTimer? _fadeTimer;

    public AnnotationOverlayWindow()
    {
        InitializeComponent();
        SourceInitialized += (_, _) => PassiveOverlay.Configure(this);
    }

    public void SetCoordinateTransform(CoordinateTransform transform)
    {
        _transform = transform;
        if (_current is not null)
        {
            Show(_current);
        }
    }

    public void Show(AnnotationSet annotations)
        => ShowLayers([new AnnotationLayer(annotations, _transform)]);

    /// <summary>
    /// S1-E 落点提示：在标注层上显示即将动作的十字/轨迹（不参与命中测试，透明窗已 ClickThrough）。
    /// 与标注层共用窗口；标注被清空时提示也随 RootCanvas 清空。
    /// </summary>
    internal void ShowPointerHint(AgentPointerHint hint)
    {
        Dispatcher.Invoke(() =>
        {
            CoverVirtualScreen();
            RemovePointerHint();
            if (!IsVisible) Show();
            var root = RootCanvas;
            var added = new List<UIElement>();
            var x = hint.NormalizedX < 0 ? -1 : hint.NormalizedX / 1000d * Width;
            var y = hint.NormalizedY < 0 ? -1 : hint.NormalizedY / 1000d * Height;
            var color = ColorBrush(0xFF, 0xD1, 0x4A);
            if (x >= 0 && y >= 0)
            {
                var h = new Line { X1 = x - 12, Y1 = y, X2 = x + 12, Y2 = y, Stroke = color, StrokeThickness = 2 };
                var v = new Line { X1 = x, Y1 = y - 12, X2 = x, Y2 = y + 12, Stroke = color, StrokeThickness = 2 };
                root.Children.Add(h); root.Children.Add(v);
                added.Add(h); added.Add(v);
                _pointerHint = h;
            }
            if (hint.IsTrajectory && hint.EndX >= 0 && hint.EndY >= 0)
            {
                var ex = hint.EndX / 1000d * Width;
                var ey = hint.EndY / 1000d * Height;
                var trajectory = new Line { X1 = x, Y1 = y, X2 = ex, Y2 = ey, Stroke = color, StrokeThickness = 2, StrokeDashArray = [4, 4] };
                root.Children.Add(trajectory);
                added.Add(trajectory);
            }
            var label = new Border
            {
                Background = LabelBackground,
                BorderBrush = color,
                BorderThickness = new Thickness(2, 0, 0, 0),
                Padding = new Thickness(6, 2, 6, 2),
                Child = new TextBlock { Text = hint.Label, Foreground = color, FontSize = 12 }
            };
            Canvas.SetLeft(label, Math.Clamp((x < 0 ? 16 : x + 14), 0, Math.Max(0, Width - 200)));
            Canvas.SetTop(label, Math.Clamp((y < 0 ? 16 : y + 14), 0, Math.Max(0, Height - 40)));
            root.Children.Add(label);
            added.Add(label);
            _pointerHintElements = added;
            _pointerHint = label;
            // 视觉细节：落点提示淡入（0→1，160ms）；不影响清除与其它标注。
            foreach (var element in added)
                element.BeginAnimation(OpacityProperty, PointerHintMotion.FadeIn());
        });
    }

    internal void ClearPointerHint() => Dispatcher.Invoke(RemovePointerHint);

    private void RemovePointerHint()
    {
        // 提示与标注共用 RootCanvas：记录提示期间的子元素并在清除时只移除这些元素，标注不受影响。
        if (_pointerHintElements is { Count: > 0 })
        {
            foreach (var element in _pointerHintElements) RootCanvas.Children.Remove(element);
        }
        _pointerHintElements = [];
        _pointerHint = null;
    }

    /// <summary>替换同一观察源上的层并保留其它屏幕的标注。</summary>
    public void MergeLayer(AnnotationLayer layer)
    {
        var remaining = _layers.Where(l => l.Set.SourceId.Value != layer.Set.SourceId.Value).ToList();
        remaining.Add(layer);
        ShowLayers(remaining);
    }

    /// <summary>显示全部层。每层按自己的坐标变换放到虚拟桌面上。</summary>
    public void ShowLayers(IReadOnlyList<AnnotationLayer> layers)
    {
        _layers = layers;
        _current = layers.Count > 0 ? layers[^1].Set : null;
        Dispatcher.Invoke(() =>
        {
            CoverVirtualScreen();
            RootCanvas.Children.Clear();
            // U-1：重绘时先取消上一次淡出计时/动画并恢复不透明（默认不启用淡出）。
            StopFade();
            RootCanvas.BeginAnimation(OpacityProperty, null);
            RootCanvas.Opacity = 1;
            var labels = new List<(Border Tag, double X, double Y, double RegionHeight)>();
            var index = 0;
            foreach (var layer in layers)
            foreach (var raw in layer.Set.Rectangles)
            {
                var rect = CoordinateMapper.ToWpfDip(raw, layer.Transform);
                var area = new Rect(rect.X - Left, rect.Y - Top, rect.Width, rect.Height);
                area.Intersect(new Rect(0, 0, Width, Height));
                if (area.IsEmpty || area.Width < 1 || area.Height < 1) continue;

                var accent = Accents[index++ % Accents.Length];
                var labelAnchor = area;
                switch (rect.Shape)
                {
                    case AnnotationShape.Circle:
                        AddEllipse(area, LabelBackground, 5);
                        AddEllipse(area, MarkRed, 3);
                        accent = MarkRed;
                        break;
                    case AnnotationShape.Arrow:
                        var tip = ArrowTip(rect, layer.Transform, area);
                        var tail = ArrowTail(tip, area);
                        AddArrow(tail, tip, LabelBackground, 6);
                        AddArrow(tail, tip, MarkRed, 3.5);
                        accent = MarkRed;
                        labelAnchor = new Rect(tail, new Size(1, 1));
                        break;
                    case AnnotationShape.Note:
                        // U-1：便签 = 目标区域上的实心便签框（文字由下方 label 承载）。
                        AddNote(area, accent);
                        break;
                    default:
                        // 描边在浅色和深色画面上都能辨认。
                        AddOutline(area, LabelBackground, 4);
                        AddOutline(area, accent, 2);
                        break;
                }
                var label = new Border
                {
                    Background = LabelBackground,
                    BorderBrush = accent,
                    BorderThickness = new Thickness(2, 0, 0, 0),
                    CornerRadius = new CornerRadius(4),
                    Padding = new Thickness(7, 3, 7, 3),
                    MaxWidth = Math.Min(300, Width),
                    Child = new TextBlock
                    {
                        Text = string.IsNullOrWhiteSpace(rect.Label) ? rect.TargetDescription : rect.Label,
                        Foreground = accent,
                        FontFamily = new FontFamily("Segoe UI"),
                        FontWeight = FontWeights.SemiBold,
                        FontSize = 12,
                        TextTrimming = TextTrimming.CharacterEllipsis
                    }
                };
                labels.Add((label, labelAnchor.X, labelAnchor.Y, labelAnchor.Height));
            }

            foreach (var (label, x, y, regionHeight) in labels)
            {
                label.Measure(new Size(Math.Min(300, Width), double.PositiveInfinity));
                var labelTop = y >= label.DesiredSize.Height + 4
                    ? y - label.DesiredSize.Height - 4
                    : y + regionHeight + 4;
                Canvas.SetLeft(label, Math.Clamp(x, 0, Math.Max(0, Width - label.DesiredSize.Width)));
                Canvas.SetTop(label, Math.Clamp(labelTop, 0, Math.Max(0, Height - label.DesiredSize.Height)));
                RootCanvas.Children.Add(label);
            }

            if (labels.Count == 0) Hide();
            else
            {
                if (!IsVisible) Show();
                StartFadeIfConfigured();
            }
        });
    }

    // ---- U-1 便签与淡出（淡出由 OURSKY_ANNOTATION_FADE_MS 启用；默认关闭）----

    private void AddNote(Rect area, Brush stroke)
    {
        var note = new Rectangle
        {
            Width = area.Width,
            Height = area.Height,
            RadiusX = 6,
            RadiusY = 6,
            Fill = LabelBackground,
            Opacity = 0.92,
            Stroke = stroke,
            StrokeThickness = 2
        };
        Canvas.SetLeft(note, area.X);
        Canvas.SetTop(note, area.Y);
        RootCanvas.Children.Add(note);
    }

    private void StartFadeIfConfigured()
    {
        StopFade();
        var ms = AnnotationFadePolicy.FadeMs;
        if (ms <= 0) return;
        _fadeTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(ms) };
        _fadeTimer.Tick += (_, _) =>
        {
            StopFade();
            BeginFadeOut();
        };
        _fadeTimer.Start();
    }

    private void BeginFadeOut()
    {
        var animation = new DoubleAnimation(1, 0, TimeSpan.FromMilliseconds(400));
        animation.Completed += (_, _) => Clear();
        RootCanvas.BeginAnimation(OpacityProperty, animation);
    }

    private void StopFade()
    {
        if (_fadeTimer is null) return;
        _fadeTimer.Stop();
        _fadeTimer = null;
    }

    private Point ArrowTip(AnnotationRect rect, CoordinateTransform transform, Rect area)
    {
        if (rect.EndX is { } ex && rect.EndY is { } ey)
        {
            var mapped = CoordinateMapper.ToWpfDip(rect with { X = ex, Y = ey, Width = 1, Height = 1, EndX = null, EndY = null }, transform);
            return new Point(mapped.X - Left, mapped.Y - Top);
        }
        // 指向目标框左上角，稍微离开边缘。
        return new Point(area.X - 2, area.Y - 2);
    }

    private static Point ArrowTail(Point tip, Rect area)
    {
        var length = Math.Clamp(Math.Max(area.Width, area.Height) * 0.9, 48, 140);
        return new Point(tip.X - length * 0.75, tip.Y - length * 0.66);
    }

    private void AddArrow(Point tail, Point tip, Brush stroke, double thickness)
    {
        var line = new Line
        {
            X1 = tail.X, Y1 = tail.Y, X2 = tip.X, Y2 = tip.Y,
            Stroke = stroke, StrokeThickness = thickness,
            StrokeStartLineCap = PenLineCap.Round
        };
        RootCanvas.Children.Add(line);
        var angle = Math.Atan2(tip.Y - tail.Y, tip.X - tail.X);
        var head = Math.Max(12, thickness * 4);
        var spread = Math.PI / 7;
        var p1 = new Point(tip.X - head * Math.Cos(angle - spread), tip.Y - head * Math.Sin(angle - spread));
        var p2 = new Point(tip.X - head * Math.Cos(angle + spread), tip.Y - head * Math.Sin(angle + spread));
        RootCanvas.Children.Add(new Polygon
        {
            Points = [tip, p1, p2],
            Fill = stroke,
            Stroke = stroke,
            StrokeThickness = 1
        });
    }

    private void AddEllipse(Rect area, Brush stroke, double thickness)
    {
        // 圈选比目标框略大，避免压住文字。
        var pad = 6;
        var ellipse = new Ellipse
        {
            Width = area.Width + pad * 2,
            Height = area.Height + pad * 2,
            Stroke = stroke,
            StrokeThickness = thickness
        };
        Canvas.SetLeft(ellipse, area.X - pad);
        Canvas.SetTop(ellipse, area.Y - pad);
        RootCanvas.Children.Add(ellipse);
    }

    private void AddOutline(Rect area, Brush stroke, double thickness)
    {
        var outline = new Rectangle
        {
            Width = area.Width,
            Height = area.Height,
            RadiusX = 4,
            RadiusY = 4,
            Stroke = stroke,
            StrokeThickness = thickness
        };
        Canvas.SetLeft(outline, area.X);
        Canvas.SetTop(outline, area.Y);
        RootCanvas.Children.Add(outline);
    }

    public void Clear()
    {
        _current = null;
        _layers = [];
        Dispatcher.Invoke(() =>
        {
            StopFade();
            RootCanvas.BeginAnimation(OpacityProperty, null);
            RootCanvas.Opacity = 1;
            RootCanvas.Children.Clear();
            Hide();
        });
    }

    public void ClearSource(SourceId sourceId)
    {
        var remaining = _layers.Where(l => l.Set.SourceId.Value != sourceId.Value).ToArray();
        if (remaining.Length == 0) Clear();
        else ShowLayers(remaining);
    }

    public bool HasMarks => _layers.Count > 0;

    public void ClearTurn(TurnId turnId)
    {
        if (_layers.Any(l => l.Set.TurnId == turnId))
        {
            var remaining = _layers.Where(l => l.Set.TurnId != turnId).ToArray();
            if (remaining.Length == 0) Clear();
            else ShowLayers(remaining);
        }
    }

    public void ClearIfStale(SourceId sourceId, long frameId)
    {
        var stale = _layers.Where(l => l.Set.SourceId.Value == sourceId.Value && l.Set.FrameId != frameId).ToArray();
        if (stale.Length == 0) return;
        var remaining = _layers.Except(stale).ToArray();
        if (remaining.Length == 0) Clear();
        else ShowLayers(remaining);
    }

    private void CoverVirtualScreen()
    {
        Left = SystemParameters.VirtualScreenLeft;
        Top = SystemParameters.VirtualScreenTop;
        Width = SystemParameters.VirtualScreenWidth;
        Height = SystemParameters.VirtualScreenHeight;
    }

    private static Brush ColorBrush(byte r, byte g, byte b)
    {
        var brush = new SolidColorBrush(Color.FromRgb(r, g, b));
        brush.Freeze();
        return brush;
    }
}

namespace OurSky.Annotations;

using OurSky.Capture;
using OurSky.Sessions;

/// <summary>一层标注：属于某个观察源，带该来源画面的坐标变换。</summary>
public sealed record AnnotationLayer(AnnotationSet Set, CoordinateTransform Transform);

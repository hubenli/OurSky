namespace OurSky.Annotations;

using OurSky.Sessions;

/// <summary>可在 UI 线程挂接真实标注窗的定位器，便于 DI 在 App 启动早期解析。</summary>
public sealed class AnnotationOverlayLocator : IAnnotationOverlay
{
    private IAnnotationOverlay _inner = new NullAnnotationOverlay();

    public void Attach(IAnnotationOverlay overlay)
    {
        _inner = overlay ?? new NullAnnotationOverlay();
    }

    public void Show(AnnotationSet annotations) => _inner.Show(annotations);
    public void Clear() => _inner.Clear();
    public void ClearTurn(TurnId turnId) => _inner.ClearTurn(turnId);
    public void ClearIfStale(SourceId sourceId, long frameId) => _inner.ClearIfStale(sourceId, frameId);
    public void ShowLayers(IReadOnlyList<AnnotationLayer> layers) => _inner.ShowLayers(layers);
    public void ClearSource(SourceId sourceId) => _inner.ClearSource(sourceId);
    public bool HasMarks => _inner.HasMarks;
}

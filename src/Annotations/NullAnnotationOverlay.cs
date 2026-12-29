namespace OurSky.Annotations;

using OurSky.Sessions;

public sealed class NullAnnotationOverlay : IAnnotationOverlay
{
    public void Show(AnnotationSet annotations) { }
    public void Clear() { }
    public void ClearTurn(TurnId turnId) { }
    public void ClearIfStale(SourceId sourceId, long frameId) { }
    public void ShowLayers(IReadOnlyList<AnnotationLayer> layers) { }
    public void ClearSource(SourceId sourceId) { }
    public bool HasMarks => false;
}

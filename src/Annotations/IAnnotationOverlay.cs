namespace OurSky.Annotations;

using OurSky.Sessions;

/// <summary>可点击穿透的标注层。目标消失或帧失效时先撤框。</summary>
public interface IAnnotationOverlay
{
    void Show(AnnotationSet annotations);
    void Clear();
    void ClearTurn(TurnId turnId);

    /// <summary>若当前标注不属于该帧/来源，立即撤下（C2.2 旧帧标注撤销）。</summary>
    void ClearIfStale(SourceId sourceId, long frameId);

    /// <summary>同时显示多块屏幕上的标注层。</summary>
    void ShowLayers(IReadOnlyList<AnnotationLayer> layers);

    /// <summary>只清除指定观察源上的标注，其它屏幕保留。</summary>
    void ClearSource(SourceId sourceId);

    /// <summary>当前是否还有可见标注。</summary>
    bool HasMarks { get; }
}

using OurSky.Agent;

namespace OurSky.Agent;

/// <summary>落点提示的展示抽象；真机由主窗口用透明标注层实现，测试可用替身断言调用顺序。</summary>
internal interface IAgentPointerSink
{
    /// <summary>动作派发前显示提示；返回的句柄在动作返回后交给 Clear。</summary>
    void Show(AgentPointerHint hint);
    void Clear();
}

/// <summary>不显示任何提示的空实现（默认）。</summary>
internal sealed class NullAgentPointerSink : IAgentPointerSink
{
    public static NullAgentPointerSink Instance { get; } = new();
    public void Show(AgentPointerHint hint) { }
    public void Clear() { }
}

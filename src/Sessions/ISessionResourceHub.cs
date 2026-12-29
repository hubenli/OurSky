namespace OurSky.Sessions;

/// <summary>会话级资源释放：停止/结束时幂等调用，重复停止不重复释放副作用。</summary>
public interface ISessionResourceHub
{
    void Register(string name, Func<CancellationToken, Task> releaseAsync);
    Task ReleaseAllAsync(CancellationToken cancellationToken = default);
    void ResetForNewSession();
    bool HasReleased { get; }
    IReadOnlyList<string> LastReleasedNames { get; }
}

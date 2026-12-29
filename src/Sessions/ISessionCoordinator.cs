namespace OurSky.Sessions;

/// <summary>
/// 会话协调：区分会话、观察源、对话轮次和任务；处理取消、过期、暂停和恢复。
/// 停止信号优先于排队的动作和音频。
/// </summary>
public interface ISessionCoordinator
{
    SessionLifecycleState State { get; }
    SessionId? CurrentSessionId { get; }
    TurnId? CurrentTurnId { get; }
    ObservationSource? CurrentSource { get; }

    event EventHandler<SessionLifecycleState>? StateChanged;

    Task<SessionId> StartSelectingSourceAsync(CancellationToken cancellationToken = default);
    Task<SessionId> StartTextSessionAsync(CancellationToken cancellationToken = default);
    Task BeginObservingAsync(ObservationSource source, CancellationToken cancellationToken = default);
    Task PauseAsync(CancellationToken cancellationToken = default);
    Task ResumeAsync(CancellationToken cancellationToken = default);
    Task EndAsync(CancellationToken cancellationToken = default);
    Task StopCurrentTurnAsync(CancellationToken cancellationToken = default);

    TurnId BeginTurn();
    bool IsTurnActive(TurnId turnId);
}

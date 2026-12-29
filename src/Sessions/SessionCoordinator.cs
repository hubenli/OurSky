using Microsoft.Extensions.Logging;

namespace OurSky.Sessions;

/// <summary>会话协调：停止优先于排队答复；结束时幂等释放资源。</summary>
public sealed class SessionCoordinator : ISessionCoordinator
{
    private readonly ILogger<SessionCoordinator> _logger;
    private readonly ISessionResourceHub _resources;
    private readonly object _gate = new();
    private SessionLifecycleState _state = SessionLifecycleState.NotStarted;
    private SessionId? _sessionId;
    private TurnId? _turnId;
    private ObservationSource? _source;
    private CancellationTokenSource? _turnCts;

    public SessionCoordinator(ILogger<SessionCoordinator> logger, ISessionResourceHub resources)
    {
        _logger = logger;
        _resources = resources;
    }

    public SessionLifecycleState State
    {
        get { lock (_gate) return _state; }
    }

    public SessionId? CurrentSessionId
    {
        get { lock (_gate) return _sessionId; }
    }

    public TurnId? CurrentTurnId
    {
        get { lock (_gate) return _turnId; }
    }

    public ObservationSource? CurrentSource
    {
        get { lock (_gate) return _source; }
    }

    public event EventHandler<SessionLifecycleState>? StateChanged;

    public Task<SessionId> StartSelectingSourceAsync(CancellationToken cancellationToken = default)
        => StartSession(SessionLifecycleState.SelectingSource, cancellationToken);

    public Task<SessionId> StartTextSessionAsync(CancellationToken cancellationToken = default)
        => StartSession(SessionLifecycleState.TextOnly, cancellationToken);

    private Task<SessionId> StartSession(SessionLifecycleState initial, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        lock (_gate)
        {
            _resources.ResetForNewSession();
            _sessionId = SessionId.New();
            _source = null;
            _turnId = null;
            _turnCts?.Cancel();
            _turnCts?.Dispose();
            _turnCts = null;
            SetState_NoLock(initial);
            _logger.LogInformation("Session {SessionId} started in {State}", _sessionId, initial);
            return Task.FromResult(_sessionId.Value);
        }
    }

    public Task BeginObservingAsync(ObservationSource source, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(source);
        lock (_gate)
        {
            if (_state == SessionLifecycleState.Ended)
            {
                throw new InvalidOperationException("Session has ended. Start a new session first.");
            }

            _sessionId ??= SessionId.New();
            _source = source;
            SetState_NoLock(SessionLifecycleState.Observing);
            _logger.LogInformation("Session {SessionId} observing {Source}", _sessionId, source.Id);
            return Task.CompletedTask;
        }
    }

    public Task PauseAsync(CancellationToken cancellationToken = default)
    {
        lock (_gate)
        {
            if (_state == SessionLifecycleState.Observing)
            {
                SetState_NoLock(SessionLifecycleState.Paused);
            }
            return Task.CompletedTask;
        }
    }

    public Task ResumeAsync(CancellationToken cancellationToken = default)
    {
        lock (_gate)
        {
            if (_state == SessionLifecycleState.Paused && _source is not null)
            {
                SetState_NoLock(SessionLifecycleState.Observing);
            }
            return Task.CompletedTask;
        }
    }

    public async Task EndAsync(CancellationToken cancellationToken = default)
    {
        CancellationTokenSource? oldTurn;
        lock (_gate)
        {
            oldTurn = _turnCts;
            _turnCts = null;
            _turnId = null;
            _source = null;
            SetState_NoLock(SessionLifecycleState.Ended);
            _logger.LogInformation("Session {SessionId} ended", _sessionId);
        }

        oldTurn?.Cancel();
        oldTurn?.Dispose();
        await _resources.ReleaseAllAsync(cancellationToken).ConfigureAwait(false);
    }

    public Task StopCurrentTurnAsync(CancellationToken cancellationToken = default)
    {
        CancellationTokenSource? oldTurn;
        lock (_gate)
        {
            oldTurn = _turnCts;
            _turnCts = null;
            _turnId = null;
            _logger.LogInformation("Turn stopped for session {SessionId}", _sessionId);
        }

        oldTurn?.Cancel();
        oldTurn?.Dispose();
        return Task.CompletedTask;
    }

    public TurnId BeginTurn()
    {
        lock (_gate)
        {
            if (_state is SessionLifecycleState.NotStarted or SessionLifecycleState.Ended)
            {
                throw new InvalidOperationException("Cannot begin a turn outside an active session.");
            }

            _turnCts?.Cancel();
            _turnCts?.Dispose();
            _turnCts = new CancellationTokenSource();
            _turnId = TurnId.New();
            return _turnId.Value;
        }
    }

    public bool IsTurnActive(TurnId turnId)
    {
        lock (_gate)
        {
            return _turnId == turnId && _turnCts is { IsCancellationRequested: false };
        }
    }

    private void SetState_NoLock(SessionLifecycleState next)
    {
        if (_state == next) return;
        _state = next;
        StateChanged?.Invoke(this, next);
    }
}

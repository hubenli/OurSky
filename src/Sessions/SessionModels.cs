namespace OurSky.Sessions;

/// <summary>会话生命周期状态（文档 §5.3）。</summary>
public enum SessionLifecycleState
{
    NotStarted = 0,
    SelectingSource = 1,
    Observing = 2,
    Paused = 3,
    Ended = 4,
    TextOnly = 5
}

public readonly record struct SessionId(Guid Value)
{
    public static SessionId New() => new(Guid.NewGuid());
    public override string ToString() => Value.ToString("N");
}

public readonly record struct TurnId(Guid Value)
{
    public static TurnId New() => new(Guid.NewGuid());
    public override string ToString() => Value.ToString("N");
}

public readonly record struct TaskId(Guid Value)
{
    public static TaskId New() => new(Guid.NewGuid());
    public override string ToString() => Value.ToString("N");
}

public readonly record struct SourceId(string Value)
{
    public override string ToString() => Value;
}

public enum ObservationSourceKind
{
    Window = 0,
    Display = 1
}

public sealed record ObservationSource(
    SourceId Id,
    ObservationSourceKind Kind,
    string DisplayName,
    int? ProcessId = null);

public enum TaskLifecycleState
{
    Drafting = 0,
    AwaitingAuthorization = 1,
    ExecutingStep = 2,
    Verifying = 3,
    AwaitingSensitiveConfirmation = 4,
    Completed = 5,
    Stopped = 6
}

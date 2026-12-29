namespace OurSky.Automation.Execution;


public enum ExecutionOutcomeKind
{
    Succeeded = 0,
    Failed = 1,
    Unknown = 2,
    Blocked = 3,
    Cancelled = 4
}

public sealed record ExecutionResult(
    ExecutionOutcomeKind Kind,
    string Message,
    string? EvidenceSummary = null);

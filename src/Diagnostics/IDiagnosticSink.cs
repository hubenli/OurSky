using Microsoft.Extensions.Logging;
namespace OurSky.Diagnostics;

/// <summary>脱敏诊断：仅事件类型、耗时、计数与错误分类。</summary>
public sealed record DiagnosticEvent(
    string EventType,
    TimeSpan? Duration = null,
    int? Count = null,
    string? ErrorCategory = null,
    string? CorrelationId = null);

public interface IDiagnosticSink
{
    void Write(DiagnosticEvent diagnosticEvent);
}

public sealed class LoggingDiagnosticSink : IDiagnosticSink
{
    private readonly Microsoft.Extensions.Logging.ILogger<LoggingDiagnosticSink> _logger;

    public LoggingDiagnosticSink(Microsoft.Extensions.Logging.ILogger<LoggingDiagnosticSink> logger)
    {
        _logger = logger;
    }

    public void Write(DiagnosticEvent diagnosticEvent)
    {
        _logger.LogInformation(
            "diag {EventType} durationMs={DurationMs} count={Count} error={ErrorCategory} corr={CorrelationId}",
            diagnosticEvent.EventType,
            diagnosticEvent.Duration?.TotalMilliseconds,
            diagnosticEvent.Count,
            diagnosticEvent.ErrorCategory,
            diagnosticEvent.CorrelationId);
    }
}

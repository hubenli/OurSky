using Microsoft.Extensions.Logging;
using OurSky.Diagnostics;

namespace OurSky.Sessions;

public sealed class TurnPipeline : ITurnPipeline
{
    private readonly ISessionCoordinator _sessions;
    private readonly IDiagnosticSink _diagnostics;
    private readonly ILogger<TurnPipeline> _logger;

    public TurnPipeline(
        ISessionCoordinator sessions,
        IDiagnosticSink diagnostics,
        ILogger<TurnPipeline> logger)
    {
        _sessions = sessions;
        _diagnostics = diagnostics;
        _logger = logger;
    }

    public event EventHandler<TurnReply>? ReplyAccepted;
    public event EventHandler<TurnReply>? ReplyDiscarded;

    public Task<TurnSubmission> SubmitAsync(string userText, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(userText))
        {
            throw new ArgumentException("User text is required.", nameof(userText));
        }

        if (_sessions.State is SessionLifecycleState.NotStarted or SessionLifecycleState.Ended)
        {
            throw new InvalidOperationException("Session is not active.");
        }

        var started = DateTimeOffset.UtcNow;
        var turnId = _sessions.BeginTurn();
        _diagnostics.Write(new DiagnosticEvent(
            "turn.submit",
            Duration: null,
            Count: 1,
            CorrelationId: turnId.ToString()));

        return Task.FromResult(new TurnSubmission(turnId, userText.Trim(), started));
    }

    public async Task SimulateDelayedReplyAsync(
        TurnId turnId,
        string replyText,
        TimeSpan delay,
        CancellationToken cancellationToken = default)
    {
        if (delay > TimeSpan.Zero)
        {
            await Task.Delay(delay, cancellationToken).ConfigureAwait(false);
        }

        var reply = new TurnReply(turnId, replyText, DateTimeOffset.UtcNow);
        TryAcceptReply(reply);
    }

    public bool TryAcceptReply(TurnReply reply)
    {
        if (_sessions.IsTurnActive(reply.TurnId))
        {
            _logger.LogInformation("Accepted reply for turn {TurnId}", reply.TurnId);
            _diagnostics.Write(new DiagnosticEvent(
                "turn.reply.accepted",
                CorrelationId: reply.TurnId.ToString()));
            ReplyAccepted?.Invoke(this, reply);
            return true;
        }

        _logger.LogInformation("Discarded stale reply for turn {TurnId}", reply.TurnId);
        _diagnostics.Write(new DiagnosticEvent(
            "turn.reply.discarded",
            ErrorCategory: "stale_turn",
            CorrelationId: reply.TurnId.ToString()));
        ReplyDiscarded?.Invoke(this, reply);
        return false;
    }
}

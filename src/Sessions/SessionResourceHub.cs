using Microsoft.Extensions.Logging;

namespace OurSky.Sessions;

public sealed class SessionResourceHub : ISessionResourceHub
{
    private readonly ILogger<SessionResourceHub> _logger;
    private readonly object _gate = new();
    private readonly List<(string Name, Func<CancellationToken, Task> Release)> _resources = new();
    private bool _released;
    private List<string> _lastReleased = new();

    public SessionResourceHub(ILogger<SessionResourceHub> logger)
    {
        _logger = logger;
    }

    public bool HasReleased
    {
        get { lock (_gate) return _released; }
    }

    public IReadOnlyList<string> LastReleasedNames
    {
        get { lock (_gate) return _lastReleased; }
    }

    public void Register(string name, Func<CancellationToken, Task> releaseAsync)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        ArgumentNullException.ThrowIfNull(releaseAsync);
        lock (_gate)
        {
            _resources.RemoveAll(r => r.Name == name);
            _resources.Add((name, releaseAsync));
            _released = false;
        }
    }

    public async Task ReleaseAllAsync(CancellationToken cancellationToken = default)
    {
        List<(string Name, Func<CancellationToken, Task> Release)> snapshot;
        lock (_gate)
        {
            if (_released)
            {
                _logger.LogDebug("Resource release skipped (already released)");
                return;
            }

            _released = true;
            snapshot = _resources.ToList();
            _lastReleased = snapshot.Select(s => s.Name).ToList();
        }

        foreach (var (name, release) in snapshot)
        {
            try
            {
                await release(cancellationToken).ConfigureAwait(false);
                _logger.LogInformation("Released resource {Name}", name);
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "Failed releasing resource {Name}", name);
            }
        }
    }

    public void ResetForNewSession()
    {
        lock (_gate)
        {
            _released = false;
            _lastReleased = new();
        }
    }
}

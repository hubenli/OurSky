using Microsoft.Extensions.Logging.Abstractions;
using OurSky.Sessions;
using Xunit;

namespace OurSky.Tests.Unit;

public class SessionCoordinatorTests
{
    private static SessionCoordinator CreateSut(out SessionResourceHub hub)
    {
        hub = new SessionResourceHub(NullLogger<SessionResourceHub>.Instance);
        return new SessionCoordinator(NullLogger<SessionCoordinator>.Instance, hub);
    }

    [Fact]
    public async Task StopCurrentTurn_InvalidatesPreviousTurn()
    {
        var sut = CreateSut(out _);
        await sut.StartSelectingSourceAsync();
        await sut.BeginObservingAsync(new ObservationSource(
            new SourceId("s1"),
            ObservationSourceKind.Window,
            "Test"));

        var turn = sut.BeginTurn();
        Assert.True(sut.IsTurnActive(turn));

        await sut.StopCurrentTurnAsync();
        Assert.False(sut.IsTurnActive(turn));
    }

    [Fact]
    public async Task End_SetsEndedState_AndReleasesResourcesOnce()
    {
        var sut = CreateSut(out var hub);
        var releases = 0;
        hub.Register("demo", _ =>
        {
            Interlocked.Increment(ref releases);
            return Task.CompletedTask;
        });

        await sut.StartSelectingSourceAsync();
        await sut.EndAsync();
        await sut.EndAsync();

        Assert.Equal(SessionLifecycleState.Ended, sut.State);
        Assert.Equal(1, releases);
        Assert.True(hub.HasReleased);
    }
}

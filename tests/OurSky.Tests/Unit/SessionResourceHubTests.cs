using Microsoft.Extensions.Logging.Abstractions;
using OurSky.Sessions;
using Xunit;

namespace OurSky.Tests.Unit;

public class SessionResourceHubTests
{
    [Fact]
    public async Task ReleaseAll_IsIdempotent()
    {
        var hub = new SessionResourceHub(NullLogger<SessionResourceHub>.Instance);
        var count = 0;
        hub.Register("a", _ => { Interlocked.Increment(ref count); return Task.CompletedTask; });
        await hub.ReleaseAllAsync();
        await hub.ReleaseAllAsync();
        Assert.Equal(1, count);
    }
}

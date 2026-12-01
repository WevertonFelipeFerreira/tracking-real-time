using Tracking.Api.Sse;
using Xunit;

namespace Tracking.Tests;

public sealed class SseConnectionLimitsTests
{
    [Fact]
    public void TryAcquire_RejectsEachLimitAndReusesReleasedSlots()
    {
        var limits = new SseConnectionLimits(new TrackingOptions
        {
            MaxSseGlobal = 2,
            MaxSsePerIp = 1,
            MaxSsePerTrack = 1,
        });
        using var first = limits.TryAcquire("192.0.2.1", "track-one");
        Assert.NotNull(first);
        Assert.Null(limits.TryAcquire("192.0.2.1", "track-two"));
        Assert.Null(limits.TryAcquire("192.0.2.2", "track-one"));

        using var second = limits.TryAcquire("192.0.2.2", "track-two");
        Assert.NotNull(second);
        Assert.Null(limits.TryAcquire("192.0.2.3", "track-three"));

        first.Dispose();
        first.Dispose();
        using var reused = limits.TryAcquire("192.0.2.1", "track-one");
        Assert.NotNull(reused);
        Assert.Null(limits.TryAcquire("192.0.2.3", "track-three"));
    }
}

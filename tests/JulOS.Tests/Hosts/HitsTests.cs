using JulOS.Hosts;

namespace JulOS.Tests.Hosts;

/// <summary>The counters of the doors: a limit "per hour" holds for the whole hour, whatever the sweep of the worker does in between.</summary>
public sealed class HitsTests
{
    private sealed class Clock : TimeProvider
    {
        public DateTimeOffset Now = new(2026, 1, 1, 12, 0, 0, TimeSpan.Zero);
        public override DateTimeOffset GetUtcNow() => Now;
    }

    [Fact]
    public void A_rest_and_a_sweep_do_not_start_the_count_of_an_hour_afresh()
    {
        var clock = new Clock();
        var hits = new Hits(clock);
        var hour = TimeSpan.FromHours(1);
        for (var i = 0; i < 3; i++) Assert.True(hits.Allow("a", 3, hour));
        clock.Now += TimeSpan.FromMinutes(20);
        hits.Sweep(HitsSweepWorker.Keep);
        Assert.False(hits.Allow("a", 3, hour));
        clock.Now += TimeSpan.FromMinutes(40);
        hits.Sweep(HitsSweepWorker.Keep);
        Assert.True(hits.Allow("a", 3, hour));
    }
}

namespace JulOS.Hosts;

/// <summary>Every five minutes the counters of the agent's doors forget addresses that have not come for an hour (moved from the old worker), so the memory of a server that is looked at from the whole internet stays small.</summary>
public sealed class HitsSweepWorker(Hits hits) : BackgroundService
{
    /// <summary>How long a key without a call is kept: the longest window anybody counts in (an hour). Shorter, and a limit "per hour" would start afresh after a short rest.</summary>
    public static readonly TimeSpan Keep = TimeSpan.FromHours(1);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromMinutes(5));
        try { while (await timer.WaitForNextTickAsync(stoppingToken).ConfigureAwait(false)) hits.Sweep(Keep); }
        catch (OperationCanceledException) { /* the host stops */ }
    }
}

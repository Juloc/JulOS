namespace JulOS.Hosts;

/// <summary>Every five minutes the counters of the agent's doors forget addresses that have not come lately (moved from the old worker), so the memory of a server that is looked at from the whole internet stays small.</summary>
public sealed class HitsSweepWorker(Hits hits) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromMinutes(5));
        try { while (await timer.WaitForNextTickAsync(stoppingToken).ConfigureAwait(false)) hits.Sweep(TimeSpan.FromMinutes(5)); }
        catch (OperationCanceledException) { /* the host stops */ }
    }
}

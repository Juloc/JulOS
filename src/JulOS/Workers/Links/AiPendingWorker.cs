using Base.Data;
using Npgsql;

namespace JulOS.Links;

/// <summary>Every hour: tries again to remove the entries at the AI app that could not be removed when a link ended (<see cref="AiPending"/>). A failure of a round does not stop the worker; nothing is told to a person, the list is the record.</summary>
public sealed class AiPendingWorker(NpgsqlDataSource db, IAiEntries entries, ILogger<AiPendingWorker> log) : BackgroundService
{
    public static readonly TimeSpan Every = TimeSpan.FromHours(1);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(Every);
        do
        {
            try { if (await RetryAsync(stoppingToken) is > 0 and var left) log.LogInformation("Links: {Left} entries at the AI app are still to be removed.", left); }
            catch (OperationCanceledException) { return; }
            catch (Exception e) { log.LogWarning(e, "Links: the entries at the AI app could not be tried."); }
        }
        while (await timer.WaitForNextTickAsync(stoppingToken).ConfigureAwait(false));
    }

    /// <summary>Tries every pending entry once; what is removed leaves the list. Gives how many are still open. Each step has its own short transaction: the call to the AI app never runs inside one.</summary>
    private async Task<int> RetryAsync(CancellationToken ct)
    {
        List<Guid> all;
        await using (var tx = await SqlTx.BeginAsync(db, ct)) all = await AiPending.OldestAsync(tx, ct);
        var left = 0;
        foreach (var id in all)
        {
            try
            {
                await entries.DeleteAsync(id, ct);
                await using var tx = await SqlTx.BeginAsync(db, ct);
                await AiPending.RemoveAsync(tx, id, ct);
                await tx.CommitAsync(ct);
            }
            catch (AiEntryException) { left++; }
        }
        return left;
    }
}

using Base.Data;
using Npgsql;

namespace JulOS.Links;

/// <summary>Every hour: tries again to remove the entries at the AI app that could not be removed when a link ended (<see cref="AiPending"/>). A failure of a round does not stop the worker; nothing is told to a person, the list is the record.</summary>
public sealed class AiPendingWorker(NpgsqlDataSource db, IAiEntries entries, TimeProvider time, ILogger<AiPendingWorker> log) : BackgroundService
{
    public static readonly TimeSpan Every = TimeSpan.FromHours(1);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(Every);
        do
        {
            try { if (await RetryAsync(MinAge, stoppingToken) is > 0 and var left) log.LogInformation("Links: {Left} entries at the AI app are still to be removed.", left); }
            catch (OperationCanceledException) { return; }
            catch (Exception e) { log.LogWarning(e, "Links: the entries at the AI app could not be tried."); }
        }
        while (await timer.WaitForNextTickAsync(stoppingToken).ConfigureAwait(false));
    }

    /// <summary>A row younger than this is left alone: it may belong to a grant that is still open (<see cref="AiEntryMarks"/>).</summary>
    public static readonly TimeSpan MinAge = TimeSpan.FromMinutes(10);

    /// <summary>Tries every pending entry older than <paramref name="minAge"/> once; what is removed leaves the list, and the entry that waited for its name is renamed then. Gives how many are still open. Each step has its own short transaction: the call to the AI app never runs inside one.</summary>
    public async Task<int> RetryAsync(TimeSpan minAge, CancellationToken ct)
    {
        List<PendingEntry> all;
        await using (var tx = await SqlTx.BeginAsync(db, ct)) all = await AiPending.OldestAsync(tx, time.GetUtcNow() - minAge, ct);
        var left = 0;
        foreach (var e in all)
        {
            try
            {
                await entries.DeleteAsync(e.Id, ct);
                if (e.RenameId is { } id && e.RenameTo is { } name) { try { await entries.RenameAsync(id, name, ct); } catch (AiEntryException) { /* the helper name stays */ } }
                await using var tx = await SqlTx.BeginAsync(db, ct);
                await AiPending.RemoveAsync(tx, e.Id, ct);
                await tx.CommitAsync(ct);
            }
            catch (AiEntryException) { left++; }
        }
        return left;
    }
}

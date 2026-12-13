using Base.Data;
using Npgsql;

namespace JulOS.Links;

/// <summary>
/// The guard of an entry that was made at the AI app while a grant is still open (LVN-01). The call to the AI app cannot be undone by a rollback, so the new entry is written to <see cref="AiPending"/> in a transaction of its own, committed at once, and the grant's own transaction
/// deletes that row again: when the grant commits the row is gone, when it does not (any later step, the commit) the row stays and <see cref="AiPendingWorker"/> removes the entry that nobody holds. This is the one place that opens its own transaction, because it must not share the grant's.
/// </summary>
public sealed class AiEntryMarks(NpgsqlDataSource db)
{
    public async Task MarkAsync(Guid entryId, CancellationToken ct)
    {
        await using var tx = await SqlTx.BeginAsync(db, ct);
        await AiPending.AddAsync(tx, entryId, ct);
        await tx.CommitAsync(ct);
    }

    /// <summary>The entry was removed at once, so its row is not needed.</summary>
    public async Task ClearAsync(Guid entryId, CancellationToken ct)
    {
        await using var tx = await SqlTx.BeginAsync(db, ct);
        await AiPending.RemoveAsync(tx, entryId, ct);
        await tx.CommitAsync(ct);
    }
}

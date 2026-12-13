using Base.Data;

namespace JulOS.Links;

/// <summary>One entry waiting to be removed at the AI app; after it is gone, <c>RenameId</c> (when set) is given the name <c>RenameTo</c> (the removed entry held it).</summary>
public sealed record PendingEntry(Guid Id, Guid? RenameId, string? RenameTo);

/// <summary>
/// The entries that could not be removed, or must not be removed before something committed: kept in <c>ai_entries_pending</c> and tried again by <see cref="AiPendingWorker"/>. A key that is gone at the AI app is of no use to anybody, so a pending entry is a leftover, not a hole.
/// Three kinds of rows: a link ended while the AI app was down; the old entry of a renewed key (removed only after the grant committed, with the new entry renamed then); the new entry of a grant that is still open (<see cref="AiEntryMarks"/>, removed by the grant's own transaction).
/// Every method works inside the caller's transaction (SVC-01).
/// </summary>
public static class AiPending
{
    public static ValueTask<int> AddAsync(SqlTx tx, Guid remoteId, CancellationToken ct, Guid? renameId = null, string? renameTo = null) =>
        tx.ExecAsync("insert into ai_entries_pending (remote_id, rename_id, rename_to) values ($1, $2, $3) on conflict do nothing", ct, remoteId, renameId, renameTo);

    /// <summary>The oldest pending entries (at most 50) that are older than <paramref name="olderThan"/>: a row of a grant that is still open must not be taken.</summary>
    public static ValueTask<List<PendingEntry>> OldestAsync(SqlTx tx, DateTimeOffset olderThan, CancellationToken ct) =>
        tx.QueryAsync("select remote_id, rename_id, rename_to from ai_entries_pending where created_at < $1 order by created_at limit 50",
            r => new PendingEntry(r.GetGuid(0), r.IsDBNull(1) ? null : r.GetGuid(1), r.IsDBNull(2) ? null : r.GetString(2)), ct, olderThan);

    public static ValueTask<int> RemoveAsync(SqlTx tx, Guid remoteId, CancellationToken ct) =>
        tx.ExecAsync("delete from ai_entries_pending where remote_id = $1", ct, remoteId);
}

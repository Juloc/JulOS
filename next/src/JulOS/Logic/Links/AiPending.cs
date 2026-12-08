using Base.Data;

namespace JulOS.Links;

/// <summary>
/// The entries that could not be removed when a link ended (the AI app was down): kept in <c>ai_entries_pending</c> and tried again by <see cref="AiPendingWorker"/>. A key that is gone at the AI app is of no use to anybody, so a pending entry is a leftover, not a hole.
/// Every method works inside the caller's transaction (SVC-01).
/// </summary>
public static class AiPending
{
    public static ValueTask<int> AddAsync(SqlTx tx, Guid remoteId, CancellationToken ct) =>
        tx.ExecAsync("insert into ai_entries_pending (remote_id) values ($1) on conflict do nothing", ct, remoteId);

    /// <summary>The oldest pending entries (at most 50).</summary>
    public static ValueTask<List<Guid>> OldestAsync(SqlTx tx, CancellationToken ct) =>
        tx.QueryAsync("select remote_id from ai_entries_pending order by created_at limit 50", r => r.GetGuid(0), ct);

    public static ValueTask<int> RemoveAsync(SqlTx tx, Guid remoteId, CancellationToken ct) =>
        tx.ExecAsync("delete from ai_entries_pending where remote_id = $1", ct, remoteId);
}

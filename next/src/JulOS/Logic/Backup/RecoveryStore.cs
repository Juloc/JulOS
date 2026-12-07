using Base.Data;
using Npgsql;

namespace JulOS.Backup;

/// <summary>
/// The recovery key's table (010_backup.sql): only the secret key WRAPPED with the recovery key, never the recovery key. A new key waits as <c>pending_wrapped</c> and counts only after the person says they saved it (<see cref="ConfirmAsync"/>); until then the old one stays valid.
/// The writes run inside the transaction of their service (SVC-01), the read is for a caller with no request (the backup run).
/// </summary>
public sealed class RecoveryStore(NpgsqlDataSource db)
{
    public const string StateSql = "select wrapped is not null, created_at, confirmed_at, pending_wrapped is not null, pending_created_at from backup_recovery";

    public static RecoveryState Parse(IReadOnlyList<(bool Has, DateTimeOffset? Created, DateTimeOffset? Confirmed, bool Pending, DateTimeOffset? PendingCreated)> rows)
    {
        if (rows.Count == 0) return new("none", null, null, false);
        var r = rows[0];
        if (r.Pending) return new("pending", r.PendingCreated, r.Has ? r.Confirmed : null, r.Has);
        return r.Has ? new("confirmed", r.Created, r.Confirmed, false) : new("none", null, null, false);
    }

    public static (bool Has, DateTimeOffset? Created, DateTimeOffset? Confirmed, bool Pending, DateTimeOffset? PendingCreated) ReadState(NpgsqlDataReader r) =>
        (r.GetBoolean(0), r.IsDBNull(1) ? null : r.Time(1), r.IsDBNull(2) ? null : r.Time(2), r.GetBoolean(3), r.IsDBNull(4) ? null : r.Time(4));

    /// <summary>The confirmed wrapped key, or null when there is none (a run of the backup writes <c>secret.key.wrapped</c> only with one).</summary>
    public async Task<byte[]?> ConfirmedAsync(CancellationToken ct = default) => (await db.QueryAsync("select wrapped from backup_recovery where wrapped is not null", r => r.GetFieldValue<byte[]>(0), ct)).FirstOrDefault();

    /// <summary>A new recovery key's wrapped secret key, waiting for the person's yes. A pending one that was not confirmed is replaced.</summary>
    public static async ValueTask SetPendingAsync(SqlTx tx, byte[] wrapped, DateTimeOffset now, CancellationToken ct)
    {
        await tx.ExecAsync("""
            insert into backup_recovery (id, pending_wrapped, pending_created_at) values (true, $1, $2)
            on conflict (id) do update set pending_wrapped = $1, pending_created_at = $2
            """, ct, wrapped, now);
    }

    /// <summary>"I have saved it": the pending key counts from now on. False when none waits.</summary>
    public static async Task<bool> ConfirmAsync(SqlTx tx, DateTimeOffset now, CancellationToken ct) =>
        await tx.ExecAsync("""
            update backup_recovery set wrapped = pending_wrapped, created_at = pending_created_at, confirmed_at = $1, pending_wrapped = null, pending_created_at = null where pending_wrapped is not null
            """, ct, now) == 1;
}

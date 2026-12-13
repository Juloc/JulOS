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

    /// <summary>The moment as the database keeps it (microseconds, UTC), so the one that is shown and the one that is stored are equal.</summary>
    public static DateTimeOffset Stamp(DateTimeOffset moment) => new(moment.UtcTicks / 10 * 10, TimeSpan.Zero);

    /// <summary>The text that names a pending key in a form (its creation moment, in ticks): the confirmation names the key the person was shown.</summary>
    public static string Token(DateTimeOffset moment) => Stamp(moment).UtcTicks.ToString(System.Globalization.CultureInfo.InvariantCulture);

    private static DateTimeOffset? FromToken(string? token) =>
        long.TryParse(token?.Trim(), System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out var ticks) && ticks >= 0 && ticks <= DateTimeOffset.MaxValue.UtcTicks ? new DateTimeOffset(ticks, TimeSpan.Zero) : null;

    /// <summary>A new recovery key's wrapped secret key, waiting for the person's yes. A pending one that was not confirmed is replaced (its moment is the name of the key, <see cref="Token"/>).</summary>
    public static async ValueTask SetPendingAsync(SqlTx tx, byte[] wrapped, DateTimeOffset now, CancellationToken ct)
    {
        now = Stamp(now);
        await tx.ExecAsync("""
            insert into backup_recovery (id, pending_wrapped, pending_created_at) values (true, $1, $2)
            on conflict (id) do update set pending_wrapped = $1, pending_created_at = $2
            """, ct, wrapped, now);
    }

    /// <summary>
    /// "I have saved it": the pending key that was SHOWN counts from now on, the one named by <paramref name="token"/> (<see cref="Token"/>). <see cref="Confirmation.NoPending"/> when none waits, <see cref="Confirmation.Changed"/> when another one waits now
    /// (a second "new key" replaced the shown one): then nothing changes and the person looks at the page again.
    /// </summary>
    public static async Task<Confirmation> ConfirmAsync(SqlTx tx, string? token, DateTimeOffset now, CancellationToken ct)
    {
        var shown = FromToken(token);
        if (shown is not null && await tx.ExecAsync("""
            update backup_recovery set wrapped = pending_wrapped, created_at = pending_created_at, confirmed_at = $1, pending_wrapped = null, pending_created_at = null where pending_wrapped is not null and pending_created_at = $2
            """, ct, now, shown) == 1) return Confirmation.Done;
        var waits = (await tx.QueryAsync("select true from backup_recovery where pending_wrapped is not null", static r => r.GetBoolean(0), ct)).Count > 0;
        return waits ? Confirmation.Changed : Confirmation.NoPending;
    }

    public enum Confirmation { Done, NoPending, Changed }
}

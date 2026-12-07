using System.Text;
using Base.Accounts;
using Base.Data;

namespace JulOS.Vault;

/// <summary>
/// The statements of the vault. Every one names the app AND the person (DATA-03). The value is sealed with the base's <see cref="SecretBox"/> bound to the row's id. A write takes a transaction (it never opens one) and starts with an advisory lock of app and person,
/// so the limits and the version check see one writer at a time; the version check itself stands in the statement (<c>where version = $v</c>), not in a read before it.
/// </summary>
public static class VaultStore
{
    /// <summary>The person a sub names, if the person is active; null for an unknown sub and a blocked person alike.</summary>
    public static async ValueTask<Guid?> PersonAsync(SqlScope sql, string? sub, CancellationToken ct) =>
        Guid.TryParse(sub, out var s) ? (await sql.QueryAsync("select p.user_id from person_sub p join users u on u.id = p.user_id and u.state = 'active' where p.sub = $1", r => r.GetGuid(0), ct, s)).Select(g => (Guid?)g).FirstOrDefault() : null;

    public static async ValueTask<Guid?> PersonAsync(SqlTx tx, string? sub, CancellationToken ct) =>
        Guid.TryParse(sub, out var s) ? (await tx.QueryAsync("select p.user_id from person_sub p join users u on u.id = p.user_id and u.state = 'active' where p.sub = $1", r => r.GetGuid(0), ct, s)).Select(g => (Guid?)g).FirstOrDefault() : null;

    public static async ValueTask<List<VaultListed>> ListAsync(SqlScope sql, Guid app, Guid user, CancellationToken ct) =>
        await sql.QueryAsync("select key, version, size, updated_at from vault_entries where app_id = $1 and user_id = $2 order by key collate \"C\"",
            r => new VaultListed(r.GetString(0), r.GetInt32(1), r.GetInt32(2), r.GetFieldValue<DateTimeOffset>(3)), ct, app, user);

    /// <summary>The entry with its value opened; a value that cannot be opened (another key, damaged) is <paramref name="broken"/>.</summary>
    public static async ValueTask<(VaultEntry? Entry, bool Broken)> ReadAsync(SqlScope sql, SecretBox box, Guid app, Guid user, string key, CancellationToken ct)
    {
        var row = (await sql.QueryAsync("select id, version, updated_at, value from vault_entries where app_id = $1 and user_id = $2 and key = $3",
            r => (Id: r.GetGuid(0), Version: r.GetInt32(1), Updated: r.GetFieldValue<DateTimeOffset>(2), Value: (byte[])r[3]), ct, app, user, key)).Cast<(Guid Id, int Version, DateTimeOffset Updated, byte[] Value)?>().FirstOrDefault();
        if (row is not { } e) return (null, false);
        return box.Decrypt(e.Value, e.Id) is { } json ? (new VaultEntry(key, e.Version, e.Updated, json), false) : (null, true);
    }

    public enum Outcome { Done, Conflict, Full, Missing }

    /// <summary>Creates (<paramref name="expected"/> 0) or replaces the entry. The version that is there is given back on a conflict.</summary>
    public static async ValueTask<(Outcome Outcome, int Version)> PutAsync(SqlTx tx, SecretBox box, Guid app, Guid user, string key, int expected, string json, DateTimeOffset now, CancellationToken ct)
    {
        await Lock(tx, app, user, ct);
        var size = Encoding.UTF8.GetByteCount(json);
        var current = (await tx.QueryAsync("select id, version, size from vault_entries where app_id = $1 and user_id = $2 and key = $3", r => (Id: r.GetGuid(0), Version: r.GetInt32(1), Size: r.GetInt32(2)), ct, app, user, key))
            .Cast<(Guid Id, int Version, int Size)?>().FirstOrDefault();
        if (current is { } c0 ? c0.Version != expected : expected != 0) return (Outcome.Conflict, current?.Version ?? 0);
        var (count, total) = (await tx.QueryAsync("select count(*), coalesce(sum(size), 0) from vault_entries where app_id = $1 and user_id = $2 and key <> $3", r => (r.GetInt64(0), r.GetInt64(1)), ct, app, user, key))[0];
        if (!VaultRules.Fits((int)count, total, size)) return (Outcome.Full, 0);
        if (current is { } c)
        {
            var next = c.Version + 1;
            var changed = await tx.ExecAsync("update vault_entries set version = $5, value = $6, size = $7, updated_at = $8 where id = $1 and app_id = $2 and user_id = $3 and version = $4", ct, c.Id, app, user, c.Version, next, box.Encrypt(json, c.Id), size, now);
            return changed == 1 ? (Outcome.Done, next) : (Outcome.Conflict, c.Version);
        }
        var id = Guid.NewGuid();
        await tx.ExecAsync("insert into vault_entries (id, app_id, user_id, key, version, value, size, updated_at) values ($1, $2, $3, $4, 1, $5, $6, $7)", ct, id, app, user, key, box.Encrypt(json, id), size, now);
        return (Outcome.Done, 1);
    }

    public static async ValueTask<(Outcome Outcome, int Version)> DeleteAsync(SqlTx tx, Guid app, Guid user, string key, int expected, CancellationToken ct)
    {
        await Lock(tx, app, user, ct);
        if (await tx.ExecAsync("delete from vault_entries where app_id = $1 and user_id = $2 and key = $3 and version = $4", ct, app, user, key, expected) == 1) return (Outcome.Done, 0);
        var there = (await tx.QueryAsync("select version from vault_entries where app_id = $1 and user_id = $2 and key = $3", r => r.GetInt32(0), ct, app, user, key)).Select(v => (int?)v).FirstOrDefault();
        return there is { } v ? (Outcome.Conflict, v) : (Outcome.Missing, 0);
    }

    private static ValueTask<int> Lock(SqlTx tx, Guid app, Guid user, CancellationToken ct) =>
        tx.ExecAsync("select pg_advisory_xact_lock(hashtextextended($1::text, 0))", ct, app.ToString("N") + user.ToString("N"));
}

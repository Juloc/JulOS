using Base.Accounts;
using Base.Data;
using Npgsql;

namespace JulOS.Links;

/// <summary>
/// The install codes (table <c>app_install_codes</c>, docs/ON-BASE.md step 4; moved from the old <c>AppInstallStore</c>): a one-time code lets an app link itself at its first start. Only the hash is stored. A code is bound to ONE origin, lives 30 minutes and works once; a
/// newer code for the same origin takes the place of an older unused one. Every method works inside the transaction of its service or of the base's install exchange (the hook <see cref="ConnectOptions.Install"/> spends the code in the very transaction that makes the key, so what it
/// spends is undone when the grant cannot be made).
/// </summary>
public static class InstallCodes
{
    private const string Columns = "hash, origin, name, app_id, scopes, signin_redirect, signin_post_logout, signin_roles, replace, issued_by, expires_at, used_at, connected_app_id, link_generation, by_store";

    private static InstallCodeRow Read(NpgsqlDataReader r) => new(r.GetString(0),
        new InstallRequest(r.GetString(1), r.TextOrNull(2), r.TextOrNull(3), r.GetFieldValue<string[]>(4), r.TextOrNull(5), r.TextOrNull(6), r.TextOrNull(7) is { } roles ? roles.Split(',') : [], r.GetBoolean(8)),
        r.IsDBNull(9) ? null : r.GetGuid(9), r.Time(10), r.IsDBNull(11) ? null : r.Time(11), r.IsDBNull(12) ? null : r.GetGuid(12), r.IsDBNull(13) ? null : r.GetInt64(13), r.GetBoolean(14));

    /// <summary>
    /// Stores a code (its hash) for an origin. Unused older codes of that origin are removed, so only the newest one works, and so are codes long past their end. <paramref name="issuedBy"/> is the connected app (the store) that asked for it, null for the owner's own
    /// (<paramref name="createdBy"/> then names him). <paramref name="byStore"/>: the owner started an install at the store of JulOS (the link it makes may be replaced by a later install of the store, decision 38). False: too many codes are open at once (a code that ran out is not open).
    /// </summary>
    public static async ValueTask<bool> IssueAsync(SqlTx tx, string codeHash, InstallRequest request, Guid? issuedBy, Guid? createdBy, DateTimeOffset now, CancellationToken ct, bool byStore = false)
    {
        await tx.ExecAsync("delete from app_install_codes where (lower(origin) = lower($1) and used_at is null) or expires_at < $2", ct, request.Origin, now - LinkRules.CodeRetention);
        if ((await tx.QueryAsync("select count(*)::int from app_install_codes where used_at is null and expires_at > $1", r => r.GetInt32(0), ct, now))[0] >= LinkRules.MaxOpenCodes) return false;
        await tx.ExecAsync("""
            insert into app_install_codes (hash, origin, name, app_id, scopes, signin_redirect, signin_post_logout, signin_roles, replace, issued_by, created_by, created_at, expires_at, by_store)
            values ($1, $2, $3, $4, $5, $6, $7, $8, $9, $10, $11, $12, $13, $14)
            """, ct, codeHash, request.Origin, request.Name, request.AppId, request.Scopes, request.SigninRedirect, request.SigninPostLogout, request.SigninRoles.Length == 0 ? null : string.Join(',', request.SigninRoles), request.Replace, issuedBy, createdBy, now, now + LinkRules.CodeLifetime, byStore);
        return true;
    }

    /// <summary>The row of a code, locked: two tries at the same moment take turns.</summary>
    public static async ValueTask<InstallCodeRow?> FindAsync(SqlTx tx, string codeHash, CancellationToken ct) =>
        (await tx.QueryAsync($"select {Columns} from app_install_codes where hash = $1 for update", Read, ct, codeHash)).FirstOrDefault();

    /// <summary>Uses the code up. False: it was used already (the caller found it unused a moment ago, so this is a lost race).</summary>
    public static async ValueTask<bool> SpendAsync(SqlTx tx, string codeHash, DateTimeOffset now, CancellationToken ct) =>
        await tx.ExecAsync("update app_install_codes set used_at = $2 where hash = $1 and used_at is null", ct, codeHash, now) == 1;

    /// <summary>The exchange tells the grant hook of the base which code it spent: a setting of THIS transaction (it ends with it), so no clock and no guess is involved.</summary>
    public static ValueTask<int> RememberAsync(SqlTx tx, string codeHash, CancellationToken ct) =>
        tx.ExecAsync("select set_config('julos.install_code', $1, true)", ct, codeHash);

    /// <summary>The code the exchange spent in this transaction (see <see cref="RememberAsync"/>): the grant hook of the base finds here who installed. Null for a consent.</summary>
    public static async ValueTask<InstallCodeRow?> SpentNowAsync(SqlTx tx, CancellationToken ct) =>
        (await tx.QueryAsync($"select {Columns} from app_install_codes where hash = nullif(current_setting('julos.install_code', true), '') and used_at is not null", Read, ct)).FirstOrDefault();

    /// <summary>Notes what the exchange made, so a replay of this code can take back exactly that and nothing newer.</summary>
    public static ValueTask<int> NoteLinkAsync(SqlTx tx, string codeHash, Guid connectedAppId, long generation, CancellationToken ct) =>
        tx.ExecAsync("update app_install_codes set connected_app_id = $2, link_generation = $3 where hash = $1", ct, codeHash, connectedAppId, generation);

    /// <summary>The codes of an issuer that were not used are removed (it was unlinked or lost its rights): they die with it.</summary>
    public static ValueTask<int> DeleteUnusedOfAsync(SqlTx tx, Guid issuedBy, CancellationToken ct) =>
        tx.ExecAsync("delete from app_install_codes where issued_by = $1 and used_at is null", ct, issuedBy);

    /// <summary>Removes the codes that ran out before <paramref name="before"/> (the worker of the store, every round).</summary>
    public static ValueTask<int> PurgeAsync(SqlTx tx, DateTimeOffset before, CancellationToken ct) =>
        tx.ExecAsync("delete from app_install_codes where expires_at < $1", ct, before);
}

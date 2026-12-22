using Base.Accounts;
using Base.Data;

namespace JulOS.Google;

/// <summary>
/// The one row of <c>google_client</c> (migration 026, decision 144). The secret is sealed with the base's <see cref="SecretBox"/> bound to the row's id (<c>SealedColumns</c> knows the place); this class opens it only for the door and for a save that must tell whether it changed. Runs inside the caller's
/// transaction or read scope, opens none (SVC-01). There is at most one row, so no statement names an owner of the row: the client belongs to the installation and only the owner of the centre writes it (DATA-01).
/// </summary>
public static class GoogleStore
{
    public sealed record Row(Guid Id, string ClientId, byte[] Sealed, string[] RedirectUris, int Version, DateTimeOffset UpdatedAt);

    private const string Columns = "id, client_id, secret_sealed, redirect_uris, version, updated_at";

    public static Row Read(Npgsql.NpgsqlDataReader r) => new(r.GetGuid(0), r.GetString(1), (byte[])r[2], r.GetFieldValue<string[]>(3), r.GetInt32(4), r.GetFieldValue<DateTimeOffset>(5));

    public const string Select = "select " + Columns + " from google_client";

    public static async ValueTask<Row?> FindAsync(ISqlRead sql, CancellationToken ct) => (await sql.QueryAsync(Select, Read, ct)).FirstOrDefault();

    /// <summary>The row, locked until the end of the transaction (a save reads it, compares and writes it).</summary>
    public static async ValueTask<Row?> FindForUpdateAsync(SqlTx tx, CancellationToken ct) => (await tx.QueryAsync(Select + " for update", Read, ct)).FirstOrDefault();

    /// <summary>The secret of the row opened, or null when it cannot be opened (another key, damaged).</summary>
    public static string? Open(SecretBox box, Row row) => box.Decrypt(row.Sealed, row.Id);

    public static ValueTask<int> InsertAsync(SqlTx tx, SecretBox box, string clientId, string secret, IReadOnlyList<string> uris, DateTimeOffset now, CancellationToken ct)
    {
        var id = Guid.NewGuid();
        return tx.ExecAsync("insert into google_client (id, client_id, secret_sealed, redirect_uris, version, updated_at) values ($1, $2, $3, $4, 1, $5)", ct, id, clientId, box.Encrypt(secret, id), uris.ToArray(), now);
    }

    public static ValueTask<int> UpdateAsync(SqlTx tx, SecretBox box, Row old, string clientId, string secret, IReadOnlyList<string> uris, int version, DateTimeOffset now, CancellationToken ct) =>
        tx.ExecAsync("update google_client set client_id = $2, secret_sealed = $3, redirect_uris = $4, version = $5, updated_at = $6 where id = $1", ct, old.Id, clientId, box.Encrypt(secret, old.Id), uris.ToArray(), version, now);

    public static ValueTask<int> DeleteAsync(SqlTx tx, CancellationToken ct) => tx.ExecAsync("delete from google_client", ct);

    /// <summary>The live links that hold the right <paramref name="scope"/>: the name and the origin of each, in a fixed order.</summary>
    public const string AppsWith = "select name, origin from connected_apps where key_hash is not null and revoked_at is null and $1 = any(scopes) order by lower(name), origin";

    // ---- ending the Google grant (decision 146) ----

    /// <summary>The live links with the right <c>$1</c>, each with the sign-in client the app checks the order against, in a fixed order. Names no person: the list is of apps.</summary>
    public const string Targets = """
        select c.id, c.name, c.origin, o.client_id, o.id_token_signed_response_alg, o.backchannel_private
        from connected_apps c left join app_links l on l.connected_app_id = c.id left join oidc_apps o on o.id = l.oidc_app_id
        where c.key_hash is not null and c.revoked_at is null and $1 = any(c.scopes) order by lower(c.name), c.origin
        """;

    public static GoogleTarget ReadTarget(Npgsql.NpgsqlDataReader r) =>
        new(r.GetGuid(0), r.GetString(1), r.GetString(2), r.IsDBNull(3) ? null : r.GetString(3), r.IsDBNull(4) ? JulOS.Hub.IssuerTokens.Alg : r.GetString(4), !r.IsDBNull(5) && r.GetBoolean(5));

    /// <summary>The origins of the linked apps the person <c>$1</c> has a role in.</summary>
    public const string OriginsOfPerson = """
        select c.origin from connected_apps c join app_links l on l.connected_app_id = c.id join oidc_roles r on r.app_id = l.oidc_app_id
        where r.user_id = $1 and c.revoked_at is null
        """;

    /// <summary>The id the apps know the person <c>$1</c> by (the person's own row, DATA-03), or none: a person who never had one signed in to no app.</summary>
    public const string SubOfPerson = "select sub from person_sub where user_id = $1";

    // ---- the revokes of a deleted person that an app did not take yet (decision 146) ----

    public const string QueueRevoke = """
        insert into google_revokes (connected_app_id, sub, created_at, next_at) values ($1, $2, $3, $4)
        on conflict (connected_app_id, sub) do update set created_at = excluded.created_at, next_at = excluded.next_at, attempts = 0
        """;

    /// <summary>Claims the due rows (one call at a time sends each): the next try is 1, 2, 4 ... minutes later, at most an hour.</summary>
    public const string ClaimRevokes = """
        update google_revokes set attempts = attempts + 1, next_at = $1 + make_interval(mins => least(power(2, attempts), 60)::int)
        where (connected_app_id, sub) in (select connected_app_id, sub from google_revokes where next_at <= $1 order by next_at limit 50 for update skip locked)
        returning connected_app_id, sub
        """;

    public const string DropRevoke = "delete from google_revokes where connected_app_id = $1 and sub = $2";

    /// <summary>Rows made at or before <c>$1</c> (24 hours ago) are given up.</summary>
    public const string DropOldRevokes = "delete from google_revokes where created_at <= $1";

    public const string SweepExpiredReturns = "delete from google_returns where expires_at <= $1";

    // ---- the registered starts of a connect (decision 145) ----

    /// <summary>The registered origin of the live link that holds the right google, or null.</summary>
    public static async ValueTask<string?> LinkOriginAsync(SqlTx tx, Guid connectedAppId, string right, CancellationToken ct) =>
        (await tx.QueryAsync("select origin from connected_apps where id = $1 and key_hash is not null and revoked_at is null and $2 = any(scopes)", r => r.GetString(0), ct, connectedAppId, right)).FirstOrDefault();

    public static async ValueTask<bool> IsSetAsync(SqlTx tx, CancellationToken ct) =>
        (await tx.QueryAsync("select exists (select 1 from google_client)", r => r.GetBoolean(0), ct))[0];

    public static ValueTask<int> SweepReturnsAsync(SqlTx tx, DateTimeOffset now, CancellationToken ct) => tx.ExecAsync(SweepExpiredReturns, ct, now);

    /// <summary>Keeps a start; 0 rows when the hash is known already (old rows are swept before, so a used-up time never blocks one).</summary>
    public static ValueTask<int> InsertReturnAsync(SqlTx tx, string stateHash, Guid connectedAppId, string origin, DateTimeOffset now, DateTimeOffset expires, CancellationToken ct) =>
        tx.ExecAsync("insert into google_returns (state_hash, connected_app_id, origin, created_at, expires_at) values ($1, $2, $3, $4, $5) on conflict (state_hash) do nothing", ct, stateHash, connectedAppId, origin, now, expires);

    /// <summary>
    /// Takes the start of a connect away, in the SAME statement that finds it (one use, also for two calls at once), when its time has not run out. Then the link is asked again: alive, holding the right and still at that origin.
    /// Gives the registered origin, or null.
    /// </summary>
    public static async ValueTask<string?> TakeReturnAsync(SqlTx tx, string stateHash, string right, DateTimeOffset now, CancellationToken ct)
    {
        var taken = (await tx.QueryAsync("delete from google_returns where state_hash = $1 and expires_at > $2 returning connected_app_id, origin", r => (Link: r.GetGuid(0), Origin: r.GetString(1)), ct, stateHash, now))
            .Cast<(Guid Link, string Origin)?>().FirstOrDefault();
        if (taken is not { } row) return null;
        return await LinkOriginAsync(tx, row.Link, right, ct) == row.Origin ? row.Origin : null;
    }
}

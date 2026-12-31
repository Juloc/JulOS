using Base.Data;
using Npgsql;

namespace JulOS.Hub;

/// <summary>
/// The registered apps of the sign-in centre as the flow reads them (tables <c>oidc_apps</c> and <c>oidc_roles</c>; moved from the old <c>OidcAppStore</c>). Of the secret only the hash lies in the database. Only the pinned owner (<see cref="IssuerOwner"/>) has <c>admin</c> in
/// every app without a row; anybody else, an administrator of JulOS too, has the role that was given them in that app (decision 18). The store owns its connections like the base's stores do; the services of the flow are Execute services over it. The administration
/// (register, change, roles) is <see cref="AppRegistry"/>, which works inside the transaction of a write service.
/// </summary>
public sealed class IssuerApps(NpgsqlDataSource db)
{
    public const string AdminRole = "admin";
    public const string Columns = "id, name, client_id, secret_hash, redirect_uris, post_logout_uris, backchannel_uri, roles, enabled, created_at, secret_changed_at, backchannel_private, kind, id_token_signed_response_alg";

    private sealed record RoleRow(bool Owner, string? Given);

    public static IssuerApp Read(NpgsqlDataReader r) => new(r.GetGuid(0), r.GetString(1), r.GetString(2), r.GetString(3), r.GetFieldValue<string[]>(4), r.GetFieldValue<string[]>(5),
        r.TextOrNull(6), r.GetFieldValue<string[]>(7), r.GetBoolean(8), r.Time(9), r.Time(10), r.GetBoolean(11), r.GetString(12), r.GetString(13));

    public Task<IssuerApp?> FindAsync(Guid id, CancellationToken ct = default) => db.FirstAsync($"select {Columns} from oidc_apps where id = $1", Read, ct, id);

    public async Task<IssuerApp?> FindByClientIdAsync(string? clientId, CancellationToken ct = default) =>
        IssuerRules.LooksLikeClientId(clientId) ? await db.FirstAsync($"select {Columns} from oidc_apps where client_id = $1", Read, ct, clientId!) : null;

    /// <summary>
    /// What the scope <c>roles</c> adds for a person's role in an app (decision 124): the permission keys of the app's declaration whose roles name this role, sorted; and the quotas (none exist yet, so the map is empty).
    /// </summary>
    public async Task<RoleSet> RoleSetAsync(Guid appId, string role, CancellationToken ct = default) =>
        new([.. await db.QueryAsync("select key from oidc_app_permissions where app_id = $1 and $2 = any(roles) order by key", r => r.GetString(0), ct, appId, role)], new Dictionary<string, long?>());

    private volatile bool _pinned;

    /// <summary>
    /// The role of a person in an app, or null (no access). The owner has admin everywhere; anybody else only the role of <c>oidc_roles</c>, and only while the app still knows it. A person who is not active has none.
    /// The first time nobody was pinned yet the oldest active administrator is pinned (<see cref="IssuerOwner.PinSql"/>), so the owner never moves by chance later.
    /// </summary>
    public async Task<string?> RoleOfAsync(IssuerApp app, Guid userId, CancellationToken ct = default)
    {
        await EnsurePinnedAsync(ct);
        var row = await db.FirstAsync($"select coalesce(u.id = ({IssuerOwner.IdSql}), false), (select role from oidc_roles where app_id = $1 and user_id = u.id) from users u where u.id = $2 and u.state = 'active' and u.hub_ended_at is null",
            r => new RoleRow(r.GetBoolean(0), r.TextOrNull(1)), ct, app.Id, userId);
        if (row is null) return null;
        // the owner has admin in a base app; a standard client has its own roles and may not know "admin": the owner holds its most powerful one (the first of its declaration)
        if (row.Owner) return app.Standard && app.Roles.Length > 0 ? app.Roles[0] : AdminRole;
        return row.Given is { } role && app.Roles.Contains(role) ? role : null;
    }

    private async Task EnsurePinnedAsync(CancellationToken ct)
    {
        if (_pinned) return;
        await db.ExecAsync(IssuerOwner.PinSql, ct);
        _pinned = await db.ScalarAsync<bool>("select exists (select 1 from instance_settings where key = 'oidc.owner')", ct);          // still false before the first administrator exists
    }

    /// <summary>Whether the person is the owner of the centre, for a service that owns no transaction (<see cref="AppRegistry.IsOwnerAsync"/> is the one inside a write).</summary>
    public async Task<bool> IsOwnerAsync(Guid userId, CancellationToken ct = default)
    {
        await EnsurePinnedAsync(ct);
        return await db.ScalarAsync<bool>($"select coalesce(({IssuerOwner.IdSql}) = $1, false)", ct, userId);
    }
}

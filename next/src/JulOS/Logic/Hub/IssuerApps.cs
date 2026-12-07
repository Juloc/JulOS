using Base.Accounts;
using Base.Data;
using Npgsql;

namespace JulOS.Hub;

/// <summary>A role given to a person in an app (a row of <c>oidc_roles</c>).</summary>
public sealed record IssuerAssignment(Guid AppId, Guid UserId, string Role);

/// <summary>
/// The registered apps of the sign-in centre and the roles of the people in them (tables <c>oidc_apps</c> and <c>oidc_roles</c>; moved from the old <c>OidcAppStore</c>). Of the secret only the hash lies in the database.
/// A person with the role <c>admin</c> of JulOS has <c>admin</c> in every app without a row (in the old JulOS that was the one pinned owner: here it is everybody the base made an administrator, decision 11 of next/docs/DECISIONS.md).
/// The store owns its connections like the base's stores do; the services of the centre are Execute services over it.
/// </summary>
public sealed class IssuerApps(NpgsqlDataSource db, TimeProvider clock)
{
    public const string AdminRole = "admin";
    private const string Columns = "id, name, client_id, secret_hash, redirect_uris, post_logout_uris, backchannel_uri, roles, enabled, created_at, secret_changed_at, backchannel_private";

    private sealed record RoleRow(string[] Roles, string? Given);

    private static IssuerApp Read(NpgsqlDataReader r) => new(r.GetGuid(0), r.GetString(1), r.GetString(2), r.GetString(3), r.GetFieldValue<string[]>(4), r.GetFieldValue<string[]>(5),
        r.TextOrNull(6), r.GetFieldValue<string[]>(7), r.GetBoolean(8), r.Time(9), r.Time(10), r.GetBoolean(11));

    public Task<List<IssuerApp>> ListAsync(CancellationToken ct = default) => db.QueryAsync($"select {Columns} from oidc_apps order by lower(name)", Read, ct);

    public Task<IssuerApp?> FindAsync(Guid id, CancellationToken ct = default) => db.FirstAsync($"select {Columns} from oidc_apps where id = $1", Read, ct, id);

    public async Task<IssuerApp?> FindByClientIdAsync(string? clientId, CancellationToken ct = default) =>
        IssuerRules.LooksLikeClientId(clientId) ? await db.FirstAsync($"select {Columns} from oidc_apps where client_id = $1", Read, ct, clientId!) : null;

    /// <summary>Registers an app. Gives it and the secret in the clear (only now); null when the name is taken.</summary>
    public async Task<(IssuerApp App, string Secret)?> CreateAsync(string name, string[] redirectUris, string[] postLogoutUris, string? backchannelUri, string[] roles, bool backchannelPrivate = false, CancellationToken ct = default)
    {
        var secret = IssuerRules.NewSecret();
        try
        {
            var app = await db.FirstAsync($"insert into oidc_apps (name, client_id, secret_hash, redirect_uris, post_logout_uris, backchannel_uri, roles, created_at, secret_changed_at, backchannel_private) values ($1, $2, $3, $4, $5, $6, $7, $8, $8, $9) returning {Columns}",
                Read, ct, name.Trim(), IssuerRules.NewClientId(), IssuerRules.Hash(secret), redirectUris, postLogoutUris, backchannelUri, roles, clock.GetUtcNow(), backchannelPrivate);
            return (app!, secret);
        }
        catch (PostgresException e) when (e.SqlState == PostgresErrorCodes.UniqueViolation) { return null; }
    }

    /// <summary>Changes name, addresses and roles. A role that is gone loses its assignments (they are given back). Null: the app is missing or the name is taken.</summary>
    public async Task<(IssuerApp App, IReadOnlyList<Guid> Dropped)?> UpdateAsync(Guid id, string name, string[] redirectUris, string[] postLogoutUris, string? backchannelUri, string[] roles, bool backchannelPrivate = false, CancellationToken ct = default)
    {
        try
        {
            return await db.InTransactionAsync<(IssuerApp, IReadOnlyList<Guid>)?>(async (conn, tx) =>
            {
                IssuerApp app;
                await using (var cmd = conn.Cmd(tx, $"update oidc_apps set name = $2, redirect_uris = $3, post_logout_uris = $4, backchannel_uri = $5, roles = $6, backchannel_private = $7 where id = $1 returning {Columns}",
                    id, name.Trim(), redirectUris, postLogoutUris, backchannelUri, roles, backchannelPrivate))
                await using (var r = await cmd.ExecuteReaderAsync(ct))
                {
                    if (!await r.ReadAsync(ct)) return null;
                    app = Read(r);
                }
                var dropped = new List<Guid>();
                await using (var del = conn.Cmd(tx, "delete from oidc_roles where app_id = $1 and not (role = any($2)) returning user_id", id, roles))
                await using (var r = await del.ExecuteReaderAsync(ct))
                    while (await r.ReadAsync(ct)) dropped.Add(r.GetGuid(0));
                return (app, dropped);
            }, ct);
        }
        catch (PostgresException e) when (e.SqlState == PostgresErrorCodes.UniqueViolation) { return null; }
    }

    /// <summary>A new secret (the old one stops at once). Gives it in the clear, only now; null when the app is missing.</summary>
    public async Task<string?> NewSecretAsync(Guid id, CancellationToken ct = default)
    {
        var secret = IssuerRules.NewSecret();
        return await db.ExecAsync("update oidc_apps set secret_hash = $2, secret_changed_at = $3 where id = $1", ct, id, IssuerRules.Hash(secret), clock.GetUtcNow()) == 1 ? secret : null;
    }

    public async Task<bool> SetEnabledAsync(Guid id, bool enabled, CancellationToken ct = default) =>
        await db.ExecAsync("update oidc_apps set enabled = $2 where id = $1", ct, id, enabled) == 1;

    public async Task<bool> DeleteAsync(Guid id, CancellationToken ct = default) => await db.ExecAsync("delete from oidc_apps where id = $1", ct, id) == 1;

    public Task<List<IssuerAssignment>> AssignmentsAsync(CancellationToken ct = default) =>
        db.QueryAsync("select app_id, user_id, role from oidc_roles", r => new IssuerAssignment(r.GetGuid(0), r.GetGuid(1), r.GetString(2)), ct);

    /// <summary>
    /// The role of a person in an app, or null (no access). A person whose JulOS role is <c>admin</c> has admin everywhere; a role the app does not (any more) know does not count. A person who is not active has none.
    /// </summary>
    public async Task<string?> RoleOfAsync(IssuerApp app, Guid userId, CancellationToken ct = default)
    {
        var row = await db.FirstAsync("select u.roles, (select role from oidc_roles where app_id = $1 and user_id = u.id) from users u where u.id = $2 and u.state = 'active'",
            r => new RoleRow(r.GetFieldValue<string[]>(0), r.TextOrNull(1)), ct, app.Id, userId);
        if (row is null) return null;
        if (row.Roles.Contains(AdminRole)) return AdminRole;
        return row.Given is { } role && app.Roles.Contains(role) ? role : null;
    }

    /// <summary>Sets the role of a person (null removes it: no access). Gives whether anything changed.</summary>
    public async Task<bool> SetRoleAsync(Guid appId, Guid userId, string? role, CancellationToken ct = default)
    {
        if (role is null) return await db.ExecAsync("delete from oidc_roles where app_id = $1 and user_id = $2", ct, appId, userId) == 1;
        return await db.ExecAsync("insert into oidc_roles (app_id, user_id, role) values ($1, $2, $3) on conflict (app_id, user_id) do update set role = excluded.role where oidc_roles.role <> excluded.role", ct, appId, userId, role) == 1;
    }
}

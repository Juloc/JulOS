using Base.Data;
using Npgsql;

namespace JulOS.Hub;

/// <summary>
/// The administration of the apps and of the roles in them (tables <c>oidc_apps</c> and <c>oidc_roles</c>; moved from the old <c>OidcAppStore</c>): every method works inside the transaction of the write service that calls it and never opens or ends one (SVC-01), so a change,
/// the queue of logout tokens it causes and the line in the history stand or fall together. Nothing here decides who may: the services check that the caller is the owner of the centre (<see cref="IssuerOwner"/>) before they call it. These rows belong to the installation,
/// not to a person, so no statement names a person as the owner of a row (DATA-03); who acts is checked by <see cref="Owner"/> and written to the history.
/// </summary>
public static class AppRegistry
{
    // ---- reads: statements for the batch of a read service ----

    /// <summary>The apps without their secrets, with the number of sessions that hold a token for them.</summary>
    public const string AppsSql = """
        select a.id, a.name, a.client_id, a.redirect_uris, a.post_logout_uris, a.backchannel_uri, a.roles, a.enabled, a.created_at, a.secret_changed_at, a.backchannel_private,
               (select count(*) from oidc_grants g where g.app_id = a.id)::int, a.registration, a.default_role
        from oidc_apps a
        """;

    public const string OrderApps = " order by lower(a.name)";
    public const string OneApp = " where a.id = $1";

    public static AppView ReadApp(NpgsqlDataReader r) => new(r.GetGuid(0), r.GetString(1), r.GetString(2), r.GetFieldValue<string[]>(3), r.GetFieldValue<string[]>(4), r.TextOrNull(5), r.GetFieldValue<string[]>(6),
        r.GetBoolean(7), r.Time(8), r.Time(9), r.GetBoolean(10), r.GetInt32(11), r.GetString(12), r.TextOrNull(13));

    /// <summary>The active people (the owner is marked, and first), who may be given a role.</summary>
    public static readonly string PeopleSql = $"select u.id, u.name, coalesce(u.id = ({IssuerOwner.IdSql}), false), 'admin' = any(u.roles) from users u where u.state = 'active' and u.hub_ended_at is null order by 3 desc, lower(u.name), u.id";

    public static AppPerson ReadPerson(NpgsqlDataReader r) => new(r.GetGuid(0), r.GetString(1), r.GetBoolean(2), r.GetBoolean(3));

    /// <summary>The people who asked for access to the app and wait, oldest first (decision 28).</summary>
    public const string RequestsSql = "select q.app_id, q.user_id, u.name, q.created_at from app_requests q join users u on u.id = q.user_id where q.app_id = $1 order by q.created_at, u.name";

    public static JulOS.Access.AppRequest ReadRequest(NpgsqlDataReader r) => new(r.GetGuid(0), r.GetGuid(1), r.GetString(2), r.Time(3));

    public const string AssignmentsSql = "select app_id, user_id, role from oidc_roles";

    public static AppAssignment ReadAssignment(NpgsqlDataReader r) => new(r.GetGuid(0), r.GetGuid(1), r.GetString(2));

    // ---- the owner ----

    /// <summary>Whether the person is the owner of the centre. The first call of an installation that never pinned anybody pins the oldest active administrator (<see cref="IssuerOwner.PinSql"/>), so a later newcomer never takes the place by chance.</summary>
    public static async ValueTask<bool> IsOwnerAsync(SqlTx tx, Guid userId, CancellationToken ct)
    {
        await tx.ExecAsync(IssuerOwner.PinSql, ct);
        return (await tx.QueryAsync($"select coalesce(({IssuerOwner.IdSql}) = $1, false)", r => r.GetBoolean(0), ct, userId))[0];
    }

    public static async ValueTask<bool> SetOwnerAsync(SqlTx tx, Guid userId, CancellationToken ct) => await tx.ExecAsync(IssuerOwner.SetSql, ct, userId) == 1;

    /// <summary>The id of the owner now, or null.</summary>
    public static async ValueTask<Guid?> OwnerIdAsync(SqlTx tx, CancellationToken ct) => (await tx.QueryAsync($"select ({IssuerOwner.IdSql})", r => r.IsDBNull(0) ? (Guid?)null : r.GetGuid(0), ct))[0];

    // ---- the apps ----

    public static async ValueTask<bool> NameTakenAsync(SqlTx tx, string name, Guid? except, CancellationToken ct) =>
        (await tx.QueryAsync("select exists (select 1 from oidc_apps where lower(name) = lower($1) and ($2::uuid is null or id <> $2))", r => r.GetBoolean(0), ct, name, except))[0];

    /// <summary>Registers an app. Gives its id, its client id and the secret in the clear (only now: of the secret only the hash is stored).</summary>
    public static async ValueTask<AppRegistered> CreateAsync(SqlTx tx, CleanApp app, DateTimeOffset now, CancellationToken ct)
    {
        var secret = IssuerRules.NewSecret();
        var clientId = IssuerRules.NewClientId();
        var id = (await tx.QueryAsync(
            "insert into oidc_apps (name, client_id, secret_hash, redirect_uris, post_logout_uris, backchannel_uri, roles, created_at, secret_changed_at, backchannel_private) values ($1, $2, $3, $4, $5, $6, $7, $8, $8, $9) returning id",
            r => r.GetGuid(0), ct, app.Name, clientId, IssuerRules.Hash(secret), app.RedirectUris, app.PostLogoutUris, app.BackchannelUri, app.Roles, now, app.BackchannelPrivate))[0];
        return new AppRegistered(id, app.Name, clientId, secret);
    }

    /// <summary>
    /// Changes name, addresses and roles. A role the app no longer offers loses its assignments; the people who had it are given back (their sessions in the app end). Null when the app is missing.
    /// </summary>
    public static async ValueTask<IReadOnlyList<Guid>?> UpdateAsync(SqlTx tx, Guid id, CleanApp app, CancellationToken ct)
    {
        var changed = await tx.ExecAsync("update oidc_apps set name = $2, redirect_uris = $3, post_logout_uris = $4, backchannel_uri = $5, roles = $6, backchannel_private = $7 where id = $1", ct,
            id, app.Name, app.RedirectUris, app.PostLogoutUris, app.BackchannelUri, app.Roles, app.BackchannelPrivate);
        if (changed == 0) return null;
        return await tx.QueryAsync("delete from oidc_roles where app_id = $1 and not (role = any($2)) returning user_id", r => r.GetGuid(0), ct, id, app.Roles);
    }

    /// <summary>A new secret: the old one stops at once, and so do the refresh tokens (a holder of one logs in again). Gives the app's id, name and client id and the secret in the clear, only now; null when the app is missing.</summary>
    public static async ValueTask<AppSecret?> NewSecretAsync(SqlTx tx, Guid id, DateTimeOffset now, CancellationToken ct)
    {
        var secret = IssuerRules.NewSecret();
        var row = (await tx.QueryAsync("update oidc_apps set secret_hash = $2, secret_changed_at = $3 where id = $1 returning name, client_id", r => (Name: r.GetString(0), ClientId: r.GetString(1)), ct, id, IssuerRules.Hash(secret), now)).FirstOrDefault();
        if (row.Name is null) return null;
        await tx.ExecAsync("delete from oidc_refresh where app_id = $1", ct, id);
        return new AppSecret(id, row.Name, row.ClientId, secret);
    }

    /// <summary>Blocks or unblocks an app. Gives its name, or null when it is missing.</summary>
    public static async ValueTask<string?> SetEnabledAsync(SqlTx tx, Guid id, bool enabled, CancellationToken ct) =>
        (await tx.QueryAsync("update oidc_apps set enabled = $2 where id = $1 returning name", r => r.GetString(0), ct, id, enabled)).FirstOrDefault();

    /// <summary>Deletes an app with its roles, codes, tokens, grants and queued logouts (they hang on it). Gives its name, or null when it is missing.</summary>
    public static async ValueTask<string?> DeleteAsync(SqlTx tx, Guid id, CancellationToken ct) =>
        (await tx.QueryAsync("delete from oidc_apps where id = $1 returning name", r => r.GetString(0), ct, id)).FirstOrDefault();

    // ---- the roles ----

    /// <summary>Sets the role of a person in an app (null takes it away: no access). Gives whether anything changed.</summary>
    public static async ValueTask<bool> SetRoleAsync(SqlTx tx, Guid appId, Guid userId, string? role, CancellationToken ct)
    {
        if (role is null) return await tx.ExecAsync("delete from oidc_roles where app_id = $1 and user_id = $2", ct, appId, userId) == 1;
        return await tx.ExecAsync("insert into oidc_roles (app_id, user_id, role) values ($1, $2, $3) on conflict (app_id, user_id) do update set role = excluded.role where oidc_roles.role <> excluded.role", ct, appId, userId, role) == 1;
    }

    /// <summary>Puts the sessions of an app into the queue of the logout tokens (<paramref name="userId"/> null: of everybody), so the apps hear that they end; the same statement as the flow's (<see cref="IssuerFlow.EnqueueSql"/>).</summary>
    public static ValueTask<int> EndSessionsAsync(SqlTx tx, Guid appId, Guid? userId, string reason, DateTimeOffset now, CancellationToken ct) =>
        tx.ExecAsync(IssuerFlow.EnqueueSql, ct, appId, null, userId, reason, now);

    /// <summary>A person's role in an app went (taken, or the app no longer offers it): their sessions there end, and when no other right lets them in the app is told that the access ENDED.</summary>
    public static async ValueTask EndAccessAsync(SqlTx tx, Guid appId, Guid userId, DateTimeOffset now, CancellationToken ct)
    {
        await EndSessionsAsync(tx, appId, userId, "role_removed", now, ct);
        await TellAccessLostAsync(tx, appId, userId, now, ct);
    }

    /// <summary>Tells the app that the person's access ended, when they may not use it now (<see cref="IssuerFlow.AccessLostSql"/>); else nothing.</summary>
    public static async ValueTask TellAccessLostAsync(SqlTx tx, Guid appId, Guid userId, DateTimeOffset now, CancellationToken ct) =>
        await tx.ExecAsync(IssuerFlow.AccessLostSql, ct, appId, userId, "role_removed", now);
}

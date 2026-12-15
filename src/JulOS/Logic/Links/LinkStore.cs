using Base.Accounts;
using Base.Data;
using JulOS.Hub;
using Npgsql;

namespace JulOS.Links;

/// <summary>A row of <c>app_links</c>: what JulOS made beside a connected app of the base.</summary>
public sealed record LinkRow(Guid ConnectedAppId, Guid? OidcAppId, string? AppId, string Origin, Guid? InstalledBy, long Generation, Guid? AiRemoteId, bool ByStore = false);

/// <summary>
/// The links between a connected app of the base and what JulOS keeps for it (table <c>app_links</c>, decisions 32 to 36): the sign-in client of the centre, the id the app has itself, the entry at the AI app. Every method works inside the transaction of the base's grant (the
/// hooks of <see cref="ConnectOptions"/>) or of a service, never opens one (SVC-01), so a link and the key it belongs to stand or fall together. The sign-in client is made and renewed by <see cref="AppRegistry"/>, the same code as the owner's own page of an app.
/// </summary>
public static class LinkStore
{
    private const string Columns = "connected_app_id, oidc_app_id, app_id, origin, installed_by, generation, ai_remote_id, by_store";

    private static LinkRow Read(NpgsqlDataReader r) => new(r.GetGuid(0), r.IsDBNull(1) ? null : r.GetGuid(1), r.TextOrNull(2), r.GetString(3), r.IsDBNull(4) ? null : r.GetGuid(4), r.GetInt64(5), r.IsDBNull(6) ? null : r.GetGuid(6), r.GetBoolean(7));

    public static async ValueTask<LinkRow?> FindAsync(SqlTx tx, Guid connectedAppId, CancellationToken ct) =>
        (await tx.QueryAsync($"select {Columns} from app_links where connected_app_id = $1", Read, ct, connectedAppId)).FirstOrDefault();

    /// <summary>
    /// Writes the link of a grant: new, or the same row again (a connect, a reconnect and a reinstall are each a new generation, so a replayed install code revokes only the link it made). <paramref name="installedBy"/> is the connected app (the store) whose install
    /// made it, null for a link made on the consent page: a later consent clears it, so only an install by the same store may replace a live link. Gives the generation.
    /// </summary>
    public static async ValueTask<long> SaveAsync(SqlTx tx, ConnectedApp app, Guid? oidcAppId, Guid? installedBy, Guid? aiRemoteId, DateTimeOffset now, CancellationToken ct, bool byStore = false) =>
        (await tx.QueryAsync("""
            insert into app_links (connected_app_id, oidc_app_id, app_id, origin, installed_by, generation, ai_remote_id, linked_at, by_store) values ($1, $2, $3, $4, $5, 1, $6, $7, $8)
            on conflict (connected_app_id) do update set oidc_app_id = excluded.oidc_app_id, app_id = excluded.app_id, origin = excluded.origin, installed_by = excluded.installed_by,
              ai_remote_id = excluded.ai_remote_id, linked_at = excluded.linked_at, by_store = excluded.by_store, generation = app_links.generation + 1
            returning generation
            """, r => r.GetInt64(0), ct, app.Id, oidcAppId, app.ClientId, app.Origin, installedBy, aiRemoteId, now, byStore))[0];

    /// <summary>The other live links that name the same app by its id (the app moved to another address: its new link replaces them). Only the id the store's own code gave counts; the new link itself is <paramref name="keep"/>.</summary>
    public static ValueTask<List<(Guid Id, string Name, string Origin)>> OthersOfAppAsync(SqlTx tx, string appId, Guid keep, CancellationToken ct) =>
        tx.QueryAsync("""
            select a.id, a.name, a.origin from connected_apps a join app_links l on l.connected_app_id = a.id
            where l.app_id = $1 and a.id <> $2 and a.key_hash is not null and a.revoked_at is null order by a.linked_at
            """, r => (r.GetGuid(0), r.GetString(1), r.GetString(2)), ct, appId, keep);

    /// <summary>Sets the instance setting <c>tools.ai_origin</c> to the address of the app (the form <see cref="JulOS.Tools.ToolSettings.Rule"/> keeps) and writes the history line; the line names the address and how it came (<paramref name="how"/>), never a key.</summary>
    public static async ValueTask SetAiOriginAsync(SqlTx tx, AuditStore audit, string appOrigin, string how, CancellationToken ct)
    {
        var origin = JulOS.Tools.ToolRules.OriginOf(appOrigin) ?? throw new InvalidOperationException("The address of the AI app is not an origin.");
        await tx.ExecAsync("insert into instance_settings (key, value) values ($1, to_jsonb($2::text)) on conflict (key) do update set value = excluded.value, updated_at = now()", ct, JulOS.Tools.ToolSettings.AiKey, origin);
        await audit.AddAsync(tx, "(connect)", JulOS.Tools.ToolSettings.AiKey, null, origin + ", " + how, ct);
    }

    /// <summary>
    /// Adds rights to the live link of an app (the owner's tap on "Grant" in the store, decision 119): the key stays, the rights grow by <paramref name="add"/> (cut to what a store code may carry, in the base's order, none twice). The base's door checks read the rights of this row at every call
    /// (<c>ConnectedApps</c>), so a right added here is a right the app has at once, with no new key and no reconnect. The change is told to the hook of the base like every change of rights (<see cref="ConnectStore.NotifyChangedAsync"/>; nothing is taken away by it). Gives the rights now held, or null when
    /// there is no live link with this id.
    /// </summary>
    // TODO(L4): JulOS must not write connected_apps (a table of the base). Replace this with the base's ConnectStore.WidenAsync / service WidenConnect (base 2.0.1-dev.37) once that base is merged; then this method goes.
    public static async ValueTask<string[]?> WidenAsync(SqlTx tx, ConnectStore connect, Guid connectedAppId, IEnumerable<string> add, CancellationToken ct)
    {
        var now = (await tx.QueryAsync("select scopes from connected_apps where id = $1 and key_hash is not null and revoked_at is null for update", r => r.GetFieldValue<string[]>(0), ct, connectedAppId)).FirstOrDefault();
        if (now is null) return null;
        var after = (string[])[.. now, .. LinkRules.Cap(add, byStore: true).Where(a => !now.Contains(a))];
        if (after.Length == now.Length) return now;
        await tx.ExecAsync("update connected_apps set scopes = $2 where id = $1", ct, connectedAppId, after);
        if ((await tx.QueryAsync("select origin from connected_apps where id = $1", r => r.GetString(0), ct, connectedAppId)).FirstOrDefault() is { } origin
            && (await tx.QueryAsync(ConnectStore.ByOriginSql, ConnectStore.Read, ct, origin)).FirstOrDefault() is { } app)
            await connect.NotifyChangedAsync(tx, app, now, after, ct);
        return after;
    }

    public static ValueTask<int> ClearAiAsync(SqlTx tx, Guid connectedAppId, CancellationToken ct) =>
        tx.ExecAsync("update app_links set ai_remote_id = null where connected_app_id = $1", ct, connectedAppId);

    /// <summary>The apps a person has to know about on the page of an app: what the link of the sign-in client says (the page of the centre reads it in its batch).</summary>
    public const string ViewSql = """
        select c.id, c.origin, c.name, c.scopes, l.app_id, (c.key_hash is not null and c.revoked_at is null), coalesce(i.name, case when l.by_store then 'JulOS' end), l.linked_at
        from app_links l join connected_apps c on c.id = l.connected_app_id left join connected_apps i on i.id = l.installed_by
        where l.oidc_app_id = $1
        """;

    public static LinkView ReadView(NpgsqlDataReader r) => new(r.GetGuid(0), r.GetString(1), r.GetString(2), r.GetFieldValue<string[]>(3), r.TextOrNull(4), r.GetBoolean(5), r.TextOrNull(6), r.Time(7));

    // ---- the sign-in client ----

    /// <summary>The client of an app as it is made or renewed: its row, its client id and the secret in the clear (only now: of the secret only the hash is stored).</summary>
    public sealed record SignInClient(Guid AppId, string ClientId, string Secret);

    /// <summary>
    /// Makes the sign-in client of a link, or renews the one it has (the name stays, the addresses and roles are the request's, the secret is new and the sessions that held the old one end; a person whose role the app no longer offers is signed out of it). The names of the
    /// centre are unique: the app's own name, then with its address, then numbered. Throws when the centre has no address or the back-channel address is not allowed (a hook of the base undoes the whole grant then); the owner enters such an address himself afterwards.
    /// </summary>
    public static async ValueTask<SignInClient> EnsureClientAsync(SqlTx tx, ConnectedApp app, Guid? existing, IReadOnlyDictionary<string, string> extras, DateTimeOffset now, CancellationToken ct)
    {
        var issuer = await IssuerAddress.ReadAsync(tx, ct) ?? throw new InvalidOperationException("The sign-in centre has no address, so it cannot make a sign-in client.");
        var redirect = extras[ConnectExtra.SigninRedirect.Name];
        var roles = extras[ConnectExtra.SigninRoles.Name].Split(',');
        string[] post = extras.TryGetValue(ConnectExtra.SigninPostLogout.Name, out var p) ? [p] : [];
        var back = extras.GetValueOrDefault(ConnectExtra.SigninBackchannelLogout.Name);
        var current = existing is { } id ? (await tx.QueryAsync(AppRegistry.AppsSql + AppRegistry.OneApp, AppRegistry.ReadApp, ct, id)).FirstOrDefault() : null;
        var clean = new CleanApp(current?.Name ?? app.Name, [redirect], post, back, roles, current?.BackchannelPrivate ?? false);
        if (!AppRules.BackchannelAgainstIssuer(clean, issuer)) throw new InvalidOperationException("The address for sign-out messages is not allowed by the centre.");
        if (current is not null)
        {
            var dropped = await AppRegistry.UpdateAsync(tx, current.Id, clean, ct) ?? throw new InvalidOperationException("The sign-in client is gone.");
            foreach (var user in dropped) await AppRegistry.EndSessionsAsync(tx, current.Id, user, "role_removed", now, ct);
            var renewed = await AppRegistry.NewSecretAsync(tx, current.Id, now, ct) ?? throw new InvalidOperationException("The sign-in client is gone.");
            await AppRegistry.SetEnabledAsync(tx, current.Id, true, ct);
            await AppRegistry.EndSessionsAsync(tx, current.Id, null, "app_relinked", now, ct);          // a session that holds the old secret ends
            return new SignInClient(current.Id, renewed.ClientId, renewed.Secret);
        }
        foreach (var name in LinkRules.Names(app.Name, app.Origin))
        {
            if (await AppRegistry.NameTakenAsync(tx, name, null, ct)) continue;
            var made = await AppRegistry.CreateAsync(tx, clean with { Name = name }, now, ct);
            return new SignInClient(made.Id, made.ClientId, made.Secret);
        }
        throw new InvalidOperationException("No free name for the sign-in client.");
    }

    /// <summary>
    /// What ends with a right: the sign-in right takes the client out of service (blocked, a new unknown secret, the sessions of the app end by a logout token), the right to tools ends the yes for a chat in the app, every level a client of the AI app had in it and every open request for it
    /// (TOOLS-06: a link that comes back must not give a client the old right again). The entry at the AI app is the caller's (it is a call to another
    /// server). Nothing else is deleted: a client that is blocked comes back with a new link.
    /// </summary>
    public static async ValueTask WithdrawAsync(SqlTx tx, LinkRow link, bool signIn, bool tools, DateTimeOffset now, CancellationToken ct)
    {
        if (link.OidcAppId is not { } oidc) return;
        if (signIn)
        {
            await AppRegistry.SetEnabledAsync(tx, oidc, false, ct);
            await AppRegistry.NewSecretAsync(tx, oidc, now, ct);
            await AppRegistry.EndSessionsAsync(tx, oidc, null, "app_unlinked", now, ct);
        }
        if (!tools) return;
        await tx.ExecAsync("update tool_chat_grants set ended_at = $2, ended_by = 'unlink' where app_id = $1 and ended_at is null and expires_at > $2", ct, oidc, now);
        await JulOS.Tools.ToolStore.EndLevelsOfAppAsync(tx, oidc, ct);
        await JulOS.Tools.ToolProposals.CancelOpenOfAppAsync(tx, oidc, "unlinked", now, ct);
    }
}

using Base.Data;
using JulOS.Hub;
using Npgsql;

namespace JulOS.Tools;

/// <summary>An app of the centre the AI app named, with the person it is for: found by the address of the app and the <c>sub</c> of the person, and only when the app is on, the person is active and has a role in it (the owner has admin in every app).</summary>
public sealed record ToolTarget(Guid AppId, string AppName, string Origin, string ToolAppId, Guid UserId);

/// <summary>
/// The clients the AI app reports, the apps they may reach, what each may do in them, and the history of the door (the app links, tables <c>tool_clients</c>, <c>tool_client_apps</c>, <c>tool_audit</c>; moved from the old <c>McpClientStore</c> and
/// <c>McpAuditStore</c>). Every method works inside the transaction of the service that calls it, so a change and its history line stand or fall together. Nothing here decides who may: the services check the person (DATA-03: a row is the person's own by
/// <c>user_id</c>, and every statement that changes one names it).
/// </summary>
public static class ToolStore
{
    public const int KeepAudit = 2000;

    // ---- the apps the AI app may reach ----

    /// <summary>
    /// The apps whose tools the AI app may reach, with the address statements are for (<c>aud</c>) and the id the app has itself (the claim <c>app</c> of a chat statement): only the app of the centre that is LINKED with the right <c>tools</c> and an id of its own, and it says both itself
    /// (the connected app's origin and its client id: decision 32; the owner-written row of decision 24 is gone, decision 106). An enabled app only, and never the AI app itself (its address is the setting <see cref="ToolSettings.AiKey"/>: the contract's "the target is not the
    /// AI app"). One statement to use as a table: <c>from ({TargetsSql}) g</c>.
    /// </summary>
    public const string TargetsSql = $$"""
        select a.id as app_id, a.name, l.origin, l.client_id as tool_app
        from oidc_apps a
        join lateral (
            select c.origin, c.client_id from app_links k join connected_apps c on c.id = k.connected_app_id
            where k.oidc_app_id = a.id and c.key_hash is not null and c.revoked_at is null and 'tools' = any(c.scopes) and c.client_id is not null
            order by c.linked_at desc limit 1) l on true
        where a.enabled
          and lower(l.origin) is distinct from (select lower(s.value #>> '{}') from instance_settings s where s.key = '{{ToolSettings.AiKey}}')
        """;

    // ---- the app and the person of a call ----

    /// <summary>
    /// The app, by the address the AI app names it with, and the person, by <c>sub</c>. App, person and role share ONE refusal (null) so a caller cannot tell an unknown person from one without a role. The owner of the centre is admin in every app, as for the sign-in
    /// (<see cref="IssuerOwner"/>, decision 18).
    /// </summary>
    public static async ValueTask<ToolTarget?> ResolveAsync(SqlTx tx, string origin, Guid sub, CancellationToken ct)
    {
        await tx.ExecAsync(IssuerOwner.PinSql, ct);
        var found = await tx.QueryAsync($"""
            select g.app_id, g.name, g.origin, g.tool_app, u.id
            from ({TargetsSql}) g
            join person_sub p on p.sub = $2
            join users u on u.id = p.user_id and u.state = 'active' and u.hub_ended_at is null
            where lower(g.origin) = lower($1)
              and (u.id = ({IssuerOwner.IdSql}) or exists (select 1 from oidc_roles r where r.app_id = g.app_id and r.user_id = u.id))
            """, r => new ToolTarget(r.GetGuid(0), r.GetString(1), r.GetString(2), r.GetString(3), r.GetGuid(4)), ct, origin, sub);
        return found.Count == 1 ? found[0] : null;
    }

    /// <summary>The link origin of an app and the setting <c>store.dockerapp_origin</c>, in one statement (null when the app is off or has no tool door): what <see cref="ToolRules.SessionGrantable"/> compares.</summary>
    public const string SessionOriginsSql = "select g.origin, (select value #>> '{}' from instance_settings where key = 'store.dockerapp_origin') from (" + TargetsSql + ") g where g.app_id = $1";

    public static (string Origin, string? Docker) ReadSessionOrigins(NpgsqlDataReader r) => (r.GetString(0), r.IsDBNull(1) ? null : r.GetString(1));

    /// <summary>Whether a tool of this app may be allowed for a session (<see cref="ToolRules.SessionGrantable"/>), from the records of the transaction.</summary>
    public static async ValueTask<bool> SessionGrantableAsync(SqlTx tx, Guid appId, string tool, CancellationToken ct) =>
        (await tx.QueryAsync(SessionOriginsSql, ReadSessionOrigins, ct, appId)).FirstOrDefault() is var (origin, docker) && ToolRules.SessionGrantable(origin, docker, tool);

    // ---- clients ----

    private const string ClientColumns = "id, user_id, name, via_client, kind, trusted, active, created_at, last_used_at, auto";

    private static (ToolClient Client, Guid Id) ReadClientRow(NpgsqlDataReader r) =>
        (new ToolClient(r.GetGuid(0), r.GetGuid(1), r.GetString(2), r.GetString(3), r.GetString(4) == "assistant" ? ClientKind.Assistant : ClientKind.Agent, r.GetBoolean(5), r.GetBoolean(6), r.Time(7),
            r.IsDBNull(8) ? null : r.Time(8), new Dictionary<Guid, ClientLevel>(), r.GetBoolean(9)), r.GetGuid(0));

    public static ClientLevel Level(string? text) => text switch { "propose" => ClientLevel.Propose, "read" => ClientLevel.Read, _ => ClientLevel.None };

    public static string Word(ClientLevel level) => level switch { ClientLevel.Propose => "propose", ClientLevel.Read => "read", _ => "none" };

    private static async ValueTask<ToolClient?> WithAppsAsync(SqlTx tx, ToolClient? client, CancellationToken ct)
    {
        if (client is null) return null;
        var apps = new Dictionary<Guid, ClientLevel>();
        foreach (var (app, level) in await tx.QueryAsync("select app_id, level from tool_client_apps where client_id = $1", r => (r.GetGuid(0), Level(r.GetString(1))), ct, client.Id)) apps[app] = level;
        return client with { Apps = apps };
    }

    /// <summary>The client with this id as the AI app knows it (<c>X-Tool-Client</c>), with its levels, or null.</summary>
    public static async ValueTask<ToolClient?> FindClientAsync(SqlTx tx, string viaClient, CancellationToken ct) =>
        await WithAppsAsync(tx, (await tx.QueryAsync($"select {ClientColumns} from tool_clients where via_client = $1", r => ReadClientRow(r).Client, ct, viaClient)).FirstOrDefault(), ct);

    /// <summary>A client of this person, or null (another person's client is "not there").</summary>
    public static async ValueTask<ToolClient?> ClientOfAsync(SqlTx tx, Guid userId, Guid id, CancellationToken ct) =>
        await WithAppsAsync(tx, (await tx.QueryAsync($"select {ClientColumns} from tool_clients where id = $1 and user_id = $2", r => ReadClientRow(r).Client, ct, id, userId)).FirstOrDefault(), ct);

    /// <summary>
    /// Makes the client of the AI app's client for this person, with the kind the call names (fixed from then on) and no level anywhere until the person gives one. The name is unique per person: when "over the AI app: name" is taken the first characters of the id
    /// are added. Null: the person has too many clients, or two calls at once made it (the caller reads it again).
    /// </summary>
    public static async ValueTask<ToolClient?> CreateClientAsync(SqlTx tx, Guid userId, string viaClient, string name, string kind, CancellationToken ct)
    {
        if ((await tx.QueryAsync("select count(*)::int from tool_clients where user_id = $1", r => r.GetInt32(0), ct, userId))[0] >= ToolRules.MaxClients
            && !await PruneUnusedAsync(tx, userId, ct)) return null;
        var display = ToolRules.ViaPrefix + name;
        foreach (var candidate in new[] { display, (display.Length > 50 ? display[..50] : display) + " " + viaClient[..Math.Min(8, viaClient.Length)] })
        {
            var id = await tx.QueryAsync("insert into tool_clients (user_id, name, via_client, kind) values ($1, $2, $3, $4) on conflict do nothing returning id", r => r.GetGuid(0), ct, userId, candidate, viaClient, kind);
            if (id.Count == 1) return await ClientOfAsync(tx, userId, id[0], ct);
            if (await FindClientAsync(tx, viaClient, ct) is { } have) return have;          // another call was faster
        }
        return null;
    }

    /// <summary>
    /// A person at the limit of <see cref="ToolRules.MaxClients"/> loses the client that has been unused longest, so old clients (an AI app that reports a new id for each session) never lock the person out. Only an ACTIVE client that is not automatic (a blocked one stays: the block is the person's word; an automatic one keeps the person's tap) with no level
    /// anywhere, no open request and no use for <see cref="ToolRules.UnusedAfter"/>. False: none is old enough, so the limit stands.
    /// </summary>
    private static async ValueTask<bool> PruneUnusedAsync(SqlTx tx, Guid userId, CancellationToken ct) =>
        await tx.ExecAsync("""
            delete from tool_clients where id = (
              select k.id from tool_clients k
              where k.user_id = $1 and k.active and not k.auto and coalesce(k.last_used_at, k.created_at) < now() - $2::interval
                and not exists (select 1 from tool_client_apps a where a.client_id = k.id)
                and not exists (select 1 from tool_proposals p where p.client_id = k.id and p.state in ('waiting', 'approved', 'used'))
              order by coalesce(k.last_used_at, k.created_at) limit 1)
            """, ct, userId, ToolRules.UnusedAfter) == 1;

    /// <summary>Blocks a client of this person (it is refused with <c>client_blocked</c> from then on) or lets it in again. False: not a client of this person.</summary>
    public static async ValueTask<bool> SetActiveAsync(SqlTx tx, Guid userId, Guid clientId, bool active, CancellationToken ct) =>
        await tx.ExecAsync("update tool_clients set active = $3 where id = $1 and user_id = $2", ct, clientId, userId, active) == 1;

    /// <summary>Deletes a client of this person with its levels and permissions for a chat (cascade); its requests keep their text and lose the link (the minute cancels what is open). False: not a client of this person.</summary>
    public static async ValueTask<bool> DeleteClientAsync(SqlTx tx, Guid userId, Guid clientId, CancellationToken ct) =>
        await tx.ExecAsync("delete from tool_clients where id = $1 and user_id = $2", ct, clientId, userId) == 1;

    public static async ValueTask TouchClientAsync(SqlTx tx, Guid id, DateTimeOffset now, CancellationToken ct) =>
        await tx.ExecAsync("update tool_clients set last_used_at = $2 where id = $1 and (last_used_at is null or last_used_at < $2 - interval '1 minute')", ct, id, now);

    /// <summary>
    /// Sets what a client may do in an app. <see cref="ClientLevel.None"/> takes the row away, except for an automatic client (decision 139): there no row means propose, so a "no" is stored as a row <c>none</c> and stays. False: not a client of this person.
    /// </summary>
    public static async ValueTask<bool> SetLevelAsync(SqlTx tx, Guid userId, Guid clientId, Guid appId, ClientLevel level, CancellationToken ct)
    {
        if (await ClientOfAsync(tx, userId, clientId, ct) is not { } client) return false;
        if (level == ClientLevel.None && !client.Auto) await tx.ExecAsync("delete from tool_client_apps where client_id = $1 and app_id = $2", ct, clientId, appId);
        else await tx.ExecAsync("insert into tool_client_apps (client_id, app_id, level) values ($1, $2, $3) on conflict (client_id, app_id) do update set level = excluded.level", ct, clientId, appId, Word(level));
        return true;
    }

    /// <summary>Takes every level any client has in an app away (the app was unlinked). How many.</summary>
    public static async ValueTask<int> EndLevelsOfAppAsync(SqlTx tx, Guid appId, CancellationToken ct) =>
        await tx.ExecAsync("delete from tool_client_apps where app_id = $1", ct, appId);

    /// <summary>Turns the automatic mode of a client of this person on or off (decision 139). False: not a client of this person. The rows of explicit levels stay as they are.</summary>
    public static async ValueTask<bool> SetAutoAsync(SqlTx tx, Guid userId, Guid clientId, bool auto, CancellationToken ct) =>
        await tx.ExecAsync("update tool_clients set auto = $3 where id = $1 and user_id = $2", ct, clientId, userId, auto) == 1;

    public static async ValueTask<bool> SetTrustedAsync(SqlTx tx, Guid userId, Guid clientId, bool trusted, CancellationToken ct) =>
        await tx.ExecAsync("update tool_clients set trusted = $3 where id = $1 and user_id = $2", ct, clientId, userId, trusted) == 1;

    // ---- what a person may set a level for ----

    /// <summary>The apps the AI app may reach that the person has a role in: the only ones a level can be set for.</summary>
    public static async ValueTask<IReadOnlyList<(Guid Id, string Name)>> AppsOfAsync(SqlTx tx, Guid userId, CancellationToken ct)
    {
        await tx.ExecAsync(IssuerOwner.PinSql, ct);
        return await tx.QueryAsync($"""
            select g.app_id, g.name from ({TargetsSql}) g
            where $1 = ({IssuerOwner.IdSql}) or exists (select 1 from oidc_roles r where r.app_id = g.app_id and r.user_id = $1)
            order by lower(g.name)
            """, r => (r.GetGuid(0), r.GetString(1)), ct, userId);
    }

    // ---- history ----

    /// <summary>One line of the history of the door: names and a short code, never a value. The person keeps the last <see cref="KeepAudit"/>.</summary>
    public static async ValueTask AuditAsync(SqlTx tx, Guid userId, string client, string tool, string? app, string result, CancellationToken ct)
    {
        await tx.ExecAsync("insert into tool_audit (user_id, client_name, tool, app, result) values ($1, $2, $3, $4, $5)", ct, userId, client, tool, app, result);
        await tx.ExecAsync("delete from tool_audit where user_id = $1 and id < (select id from tool_audit where user_id = $1 order by id desc offset $2 limit 1)", ct, userId, KeepAudit);
    }
}

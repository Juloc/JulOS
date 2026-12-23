using Base.Accounts;
using Base.Data;
using Base.Service;
using JulOS.Hub;
using Npgsql;

namespace JulOS.Access;

/// <summary>
/// The rows of the way people come into an app (tables <c>app_invites</c> and <c>app_requests</c>, the columns <c>registration</c> and <c>default_role</c> of <c>oidc_apps</c>; decision 28). The instance methods own their connections (the invitation is an Execute service over
/// the base's logic, which opens its own); the static ones work inside the transaction of the write service or of the base's hook that calls them and never open or end one (SVC-01). These rows belong to the installation or to the person who is invited or who asks, never to the
/// person who acts (DATA-03); who acts is checked by the services and written to the history.
/// </summary>
public sealed class AccessStore(NpgsqlDataSource db, IssuerApps apps)
{
    public const string AppSql = "select id, name, client_id, roles, enabled, registration, default_role from oidc_apps";

    public static AppAccess ReadApp(NpgsqlDataReader r) => new(r.GetGuid(0), r.GetString(1), r.GetString(2), r.GetFieldValue<string[]>(3), r.GetBoolean(4), r.GetString(5), r.TextOrNull(6));

    /// <summary>The apps with whether the person has a role in each (an enabled app only: a blocked one invites nobody). One statement for the owner's choice and for a member's.</summary>
    public const string ChoiceSql = "select a.id, a.name, a.roles, a.registration, a.default_role, exists (select 1 from oidc_roles r where r.app_id = a.id and r.user_id = $1), coalesce((select l.origin from app_links l where l.oidc_app_id = a.id limit 1), a.redirect_uris[1]) from oidc_apps a where a.enabled order by lower(a.name), a.id";

    public static ChoiceRow ReadChoice(NpgsqlDataReader r) => new(r.GetGuid(0), r.GetString(1), r.GetFieldValue<string[]>(2), r.GetString(3), r.TextOrNull(4), r.GetBoolean(5), r.TextOrNull(6));

    /// <summary>How many requests one round of the notice worker takes.</summary>
    public const int NoticeBatch = 20;

    /// <summary>The requests the owner was not told of yet (<c>app_requests.notified</c>), oldest first, at most <see cref="NoticeBatch"/>.</summary>
    public const string UnannouncedSql = "select q.app_id, q.user_id, a.name, u.name from app_requests q join oidc_apps a on a.id = q.app_id join users u on u.id = q.user_id where not q.notified order by q.created_at limit 20";

    public static RequestNoticeRow ReadUnannounced(NpgsqlDataReader r) => new(r.GetGuid(0), r.GetGuid(1), r.GetString(2), r.GetString(3));

    /// <summary>The language of the owner of the centre (the setting <c>lang</c> of the person <see cref="IssuerOwner.IdSql"/> names), or no row.</summary>
    public static readonly string OwnerLangSql = $"select value #>> '{{}}' from user_settings where user_id = ({IssuerOwner.IdSql}) and key = 'lang'";

    /// <summary>The app a registration page names (<c>/register?for=&lt;client id&gt;</c>), or null: no hint, one that is no client id, or no such app. Not asked inside a transaction.</summary>
    public async Task<AppAccess?> FindByHintAsync(string? hint, CancellationToken ct) =>
        IssuerRules.LooksLikeClientId(hint) ? await db.FirstAsync($"{AppSql} where client_id = $1", ReadApp, ct, hint!) : null;

    /// <summary>Whether the person is the owner of the centre (pins the owner at the first use, like every other question about the owner).</summary>
    public Task<bool> IsOwnerAsync(Guid userId, CancellationToken ct) => apps.IsOwnerAsync(userId, ct);

    public async Task<InviteChoices> ChoicesAsync(Guid userId, CancellationToken ct)
    {
        var owner = await apps.IsOwnerAsync(userId, ct);
        return AccessRules.Choices(owner, await db.QueryAsync(ChoiceSql, ReadChoice, ct, userId));
    }

    /// <summary>Writes what an invitation is for. A person has at most one row per app (a second invitation of the same person replaces it).</summary>
    public async Task SaveInviteAsync(Guid userId, IReadOnlyList<(Guid AppId, string Role)> roles, CancellationToken ct) =>
        await db.ExecAsync("insert into app_invites (user_id, app_id, role) select $1, a, r from unnest($2::uuid[], $3::text[]) as t(a, r) on conflict (user_id, app_id) do update set role = excluded.role", ct,
            userId, roles.Select(x => x.AppId).ToArray(), roles.Select(x => x.Role).ToArray());

    /// <summary>
    /// The facts of a person asking to come into an app named by its public client id ($1) for the person $2: the app, whether the person has a role in it (the owner has admin in every app), whether a request waits, when the last was turned away. One statement for the
    /// page that shows the button and the service that carries the ask out, so they cannot differ (<see cref="AskRules.State"/> is the one rule).
    /// </summary>
    public static readonly string AskSql = $"""
        select a.id, a.name, a.client_id, a.roles, a.enabled, a.registration, a.default_role,
            exists (select 1 from oidc_roles r where r.app_id = a.id and r.user_id = $2) or coalesce(({IssuerOwner.IdSql}) = $2, false),
            exists (select 1 from app_requests q where q.app_id = a.id and q.user_id = $2),
            (select f.refused_at from app_request_refusals f where f.app_id = a.id and f.user_id = $2)
        from oidc_apps a where a.client_id = $1
        """;

    public static AskFacts ReadAsk(NpgsqlDataReader r) => new(ReadApp(r), r.GetBoolean(7), r.GetBoolean(8), r.IsDBNull(9) ? null : r.GetFieldValue<DateTimeOffset>(9));

    private const string SettingSql = "insert into instance_settings (key, value) values ('people.registration', $1::jsonb) on conflict (key) do update set value = excluded.value, updated_at = now()";

    /// <summary>At the start: the setting of the base as the modes of the apps ask for it, whatever was stored (an administrator's own change on the installation page does not stay, decision 29), and the base's memory told.</summary>
    public async Task ApplyAsync(RegistrationPolicy policy, CancellationToken ct)
    {
        var json = System.Text.Json.JsonSerializer.Serialize(RegistrationModes.InstanceWord(await db.QueryAsync("select registration from oidc_apps", r => r.GetString(0), ct)));
        await db.ExecAsync(SettingSql, ct, json);
        policy.Apply(json);
    }

    // ---- inside a transaction ----

    /// <summary>The apps and the people's roles the invitation of a person finished now was for.</summary>
    public static ValueTask<List<(Guid AppId, string Role)>> InvitedAsync(SqlTx tx, Guid userId, CancellationToken ct) =>
        tx.QueryAsync("select app_id, role from app_invites where user_id = $1 order by app_id", r => (r.GetGuid(0), r.GetString(1)), ct, userId);

    public static ValueTask<int> ForgetInviteAsync(SqlTx tx, Guid userId, CancellationToken ct) => tx.ExecAsync("delete from app_invites where user_id = $1", ct, userId);

    public static async ValueTask<AppAccess?> AppAsync(SqlTx tx, Guid id, CancellationToken ct) => (await tx.QueryAsync($"{AppSql} where id = $1", ReadApp, ct, id)).FirstOrDefault();

    public static async ValueTask<bool> AddRequestAsync(SqlTx tx, Guid userId, Guid appId, CancellationToken ct) =>
        await tx.ExecAsync("insert into app_requests (user_id, app_id) values ($1, $2) on conflict (user_id, app_id) do nothing", ct, userId, appId) == 1;

    /// <summary>Writes when the owner turned a request away, so the person may ask again after <see cref="AskRules.AskAgainAfter"/> and not before.</summary>
    public static async ValueTask RememberRefusalAsync(SqlTx tx, Guid userId, Guid appId, DateTimeOffset now, CancellationToken ct) =>
        await tx.ExecAsync("insert into app_request_refusals (user_id, app_id, refused_at) values ($1, $2, $3) on conflict (user_id, app_id) do update set refused_at = excluded.refused_at", ct, userId, appId, now);
    /// <summary>The owner was told of the request (or there is nobody to tell: it waits on the app's page all the same): it is not announced again. The row is named by the person who asked and the app. Gives whether there was one.</summary>
    public static async ValueTask<bool> MarkAnnouncedAsync(SqlTx tx, Guid userId, Guid appId, CancellationToken ct) =>
        await tx.ExecAsync("update app_requests set notified = true where user_id = $1 and app_id = $2", ct, userId, appId) == 1;

    /// <summary>Takes a request away (it is answered). Gives whether there was one.</summary>
    public static async ValueTask<bool> DropRequestAsync(SqlTx tx, Guid userId, Guid appId, CancellationToken ct) =>
        await tx.ExecAsync("delete from app_requests where user_id = $1 and app_id = $2", ct, userId, appId) == 1;

    /// <summary>Sets mode and default role of an app. Gives its name, or null when it is missing.</summary>
    public static async ValueTask<string?> SetRegistrationAsync(SqlTx tx, Guid appId, string mode, string? defaultRole, CancellationToken ct) =>
        (await tx.QueryAsync("update oidc_apps set registration = $2, default_role = $3 where id = $1 returning name", r => r.GetString(0), ct, appId, mode, defaultRole)).FirstOrDefault();

    /// <summary>
    /// Writes the setting of the base that the modes of the apps ask for (<see cref="RegistrationModes.InstanceWord"/>) and gives its JSON, so the service tells the base's memory (<c>RegistrationPolicy.Apply</c>) when it has done its work. The state of the setting
    /// is the one place the base reads: an administrator's own change on the installation page is derived again at the next change of an app and at the start (decision 29).
    /// </summary>
    public static async ValueTask<string> SyncInstanceAsync(SqlTx tx, CancellationToken ct)
    {
        var modes = await tx.QueryAsync("select registration from oidc_apps", r => r.GetString(0), ct);
        var json = System.Text.Json.JsonSerializer.Serialize(RegistrationModes.InstanceWord(modes));
        await tx.ExecAsync(SettingSql, ct, json);
        return json;
    }
}

/// <summary>One app as the choice of an invitation reads it (see <see cref="AccessStore.ChoiceSql"/>).</summary>
public sealed record ChoiceRow(Guid AppId, string Name, string[] Roles, string Mode, string? DefaultRole, bool HasRole, string? Address = null);

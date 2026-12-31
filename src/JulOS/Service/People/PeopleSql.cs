using Base.Accounts;
using Base.Data;
using JulOS.Access;
using JulOS.Hub;
using Npgsql;

namespace JulOS.People;

/// <summary>The statements the two reads of the people app share. The owner is checked by each service before it gives anything back.</summary>
internal static class PeopleSql
{
    /// <summary>The apps that are on with the address they open at (their link, else their first return address).</summary>
    public const string Apps = """
        select a.id, a.name, coalesce((select l.origin from app_links l where l.oidc_app_id = a.id limit 1), a.redirect_uris[1]), a.roles, a.default_role
        from oidc_apps a where a.enabled order by lower(a.name), a.id
        """;

    public static PersonApp ReadApp(NpgsqlDataReader r)
    {
        var roles = r.GetFieldValue<string[]>(3);
        // a switch gives the default role of the app, else its lowest one (the last of its list); never the administrator's unless the app has nothing else
        return new PersonApp(r.GetGuid(0), r.GetString(1), r.TextOrNull(2), roles, RegistrationModes.DefaultRole(roles, r.TextOrNull(4)) ?? roles.LastOrDefault() ?? "");
    }

    public const string Roles = "select r.user_id, r.app_id, r.role from oidc_roles r join oidc_apps a on a.id = r.app_id where a.enabled and r.role = any(a.roles)";
    public const string Invited = "select i.user_id, i.app_id, i.role from app_invites i join oidc_apps a on a.id = i.app_id where a.enabled";

    public static PersonRole ReadRole(NpgsqlDataReader r) => new(r.GetGuid(0), r.GetGuid(1), r.GetString(2));

    public const string Requests = """
        select q.app_id, q.user_id, a.name, u.name, q.created_at, (select s.value #>> '{}' from user_settings s where s.user_id = u.id and s.key = 'lang')
        from app_requests q join oidc_apps a on a.id = q.app_id join users u on u.id = q.user_id
        where a.enabled and u.state = 'active' and u.hub_ended_at is null order by q.created_at, lower(u.name)
        """;

    public static WaitingRequest ReadRequest(NpgsqlDataReader r) => new(r.GetGuid(0), r.GetGuid(1), r.GetString(2), r.GetString(3), r.Time(4), r.TextOrNull(5));

    public static readonly string Owner = $"select ({IssuerOwner.IdSql})";

    public static Guid? ReadOwner(NpgsqlDataReader r) => r.IsDBNull(0) ? null : r.GetGuid(0);

    /// <summary>A device that still holds (the base's limits of idle and age).</summary>
    public static readonly string Devices = $"select id, user_agent, ip, last_seen from sessions where user_id = $1 and created_at > now() - interval '{SessionStore.MaxDays} days' and last_seen > now() - interval '{SessionStore.IdleDays} days' order by last_seen desc limit 20";

    public static PersonDevice ReadDevice(NpgsqlDataReader r) => new(r.GetGuid(0), r.TextOrNull(1), r.TextOrNull(2), r.Time(3));
}

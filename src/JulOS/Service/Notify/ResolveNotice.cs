using Base.Core;
using Base.Data;
using Base.Service;
using JulOS.Hub;
using JulOS.Tools;

namespace JulOS.Notify;

/// <summary>
/// Who a message of an app may reach (decision 65): the audience is ONLY people with a role in THAT app (the owner of the centre holds admin in every app without a row; the app's sign-in client of its link, enabled; a role the app does not offer any more counts for nothing). A person named by their sub who has no role is no recipient, and the answer
/// is the same as for an unknown sub, so an app learns nothing about who exists. A role names everybody who holds it, at most <see cref="NotifyRules.MaxRecipients"/>. An app whose link ended gets 403 <c>app_disabled</c>. Only reads; the owner of every row is the one the app's link names (DATA-03).
/// </summary>
[NoTool("a door for connected apps, never a tool (TOOL-04)")]
public sealed class ResolveNotice : Service<NotifyAsk, DoorAnswer<NoticePlan>>
{
    public static readonly DoorRefusal Disabled = new(403, "app_disabled", "This app is not (any more) connected to JulOS.");

    public override ServiceInfo Info => ServiceInfo.Door(Op.Read);

    // the role of each active person in the app: a row of oidc_roles the app still offers, and for the owner of the centre (who has no row) admin in a base app or the first role of a standard client, as at the sign-in (IssuerApps.RoleAsync)
    private static readonly string From = $"""
        from oidc_apps a
        join users u on u.state = 'active' and u.hub_ended_at is null
        left join person_sub p on p.user_id = u.id
        cross join lateral (select case when u.id = ({IssuerOwner.IdSql}) then (case when a.kind = 'standard' and cardinality(a.roles) > 0 then a.roles[1] else 'admin' end)
            else (select x.role from oidc_roles x where x.app_id = a.id and x.user_id = u.id and x.role = any(a.roles)) end as role) r
        where a.id = $1 and a.enabled and r.role is not null
        """;

    protected override async ValueTask<Result<DoorAnswer<NoticePlan>>> Run(Call<NotifyAsk> c)
    {
        var ask = c.In;
        var link = await c.Sql.QueryAsync("select oidc_app_id from app_links l join connected_apps a on a.id = l.connected_app_id where l.connected_app_id = $1 and a.revoked_at is null", r => r.IsDBNull(0) ? (Guid?)null : r.GetGuid(0), c.Ct, ask.AppId);
        if (link.Count == 0) return DoorAnswer<NoticePlan>.No(Disabled);
        if (link[0] is not { } oidc) return DoorAnswer<NoticePlan>.Yes(new NoticePlan(null, []));          // linked, but with no sign-in client: nobody has a role in it
        static NoticeRecipient Read(Npgsql.NpgsqlDataReader r) => new(r.GetGuid(0), r.IsDBNull(1) ? null : r.GetGuid(1).ToString());
        IReadOnlyList<NoticeRecipient> people;
        if (ask.Message.Audience.Person is { } sub)
            people = Guid.TryParse(sub, out var s) ? await c.Sql.QueryAsync($"select u.id, p.sub {From} and p.sub = $2", Read, c.Ct, oidc, s) : [];
        else
            people = await c.Sql.QueryAsync($"select u.id, p.sub {From} and r.role = $2 order by u.id limit $3", Read, c.Ct, oidc, ask.Message.Audience.Role!, NotifyRules.MaxRecipients);
        return DoorAnswer<NoticePlan>.Yes(new NoticePlan(oidc, people));
    }
}

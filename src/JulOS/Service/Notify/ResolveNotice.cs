using Base.Core;
using Base.Data;
using Base.Service;
using JulOS.Hub;
using JulOS.Tools;

namespace JulOS.Notify;

/// <summary>
/// Who a message of an app may reach (decision 65): the audience is ONLY people with a role in THAT app (the app's sign-in client of its link, enabled; a role the app does not offer any more counts for nothing). A person named by their sub who has no role is no recipient, and the answer
/// is the same as for an unknown sub, so an app learns nothing about who exists. A role names everybody who holds it, at most <see cref="NotifyRules.MaxRecipients"/>. An app whose link ended gets 403 <c>app_disabled</c>. Only reads; the owner of every row is the one the app's link names (DATA-03).
/// </summary>
[NoTool("a door for connected apps, never a tool (TOOL-04)")]
public sealed class ResolveNotice : Service<NotifyAsk, DoorAnswer<NoticePlan>>
{
    public static readonly DoorRefusal Disabled = new(403, "app_disabled", "This app is not (any more) connected to JulOS.");

    public override ServiceInfo Info => ServiceInfo.Door(Op.Read);

    private const string From = """
        from oidc_roles r join oidc_apps a on a.id = r.app_id and a.enabled and r.role = any(a.roles)
        join users u on u.id = r.user_id and u.state = 'active'
        left join person_sub p on p.user_id = u.id
        where r.app_id = $1
        """;

    protected override async ValueTask<Result<DoorAnswer<NoticePlan>>> Run(Call<NotifyAsk> c)
    {
        var ask = c.In;
        var link = await c.Sql.QueryAsync("select oidc_app_id from app_links l join connected_apps a on a.id = l.connected_app_id where l.connected_app_id = $1 and a.revoked_at is null", r => r.IsDBNull(0) ? (Guid?)null : r.GetGuid(0), c.Ct, ask.AppId);
        if (link.Count == 0) return DoorAnswer<NoticePlan>.No(Disabled);
        if (link[0] is not { } oidc) return DoorAnswer<NoticePlan>.Yes(new NoticePlan(null, []));          // linked, but with no sign-in client: nobody has a role in it
        static NoticeRecipient Read(Npgsql.NpgsqlDataReader r) => new(r.GetGuid(0), r.IsDBNull(1) ? r.GetGuid(0).ToString() : r.GetGuid(1).ToString());
        IReadOnlyList<NoticeRecipient> people;
        if (ask.Message.Audience.Person is { } sub)
            people = Guid.TryParse(sub, out var s) ? await c.Sql.QueryAsync($"select u.id, p.sub {From} and p.sub = $2", Read, c.Ct, oidc, s) : [];
        else
            people = await c.Sql.QueryAsync($"select u.id, p.sub {From} and r.role = $2 order by u.id limit $3", Read, c.Ct, oidc, ask.Message.Audience.Role!, NotifyRules.MaxRecipients);
        return DoorAnswer<NoticePlan>.Yes(new NoticePlan(oidc, people));
    }
}

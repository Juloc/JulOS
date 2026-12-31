using Base.Core;
using Base.Data;
using Base.Service;
using JulOS.Hub;
using JulOS.Tools;
using Microsoft.Extensions.Logging;

namespace JulOS.Notify;

/// <summary>
/// Who a message of a foreign app may reach (decision 129): ONLY people who hold a role in THAT client. <c>admins</c> are the people who hold its first role (the most powerful one; the owner of the centre holds it without a row, decision 124), <c>everyone</c> everybody with any role it still
/// offers (the owner too), <c>person</c> the one person whose sub is named, and only when they hold a role: a person without one is no recipient, and the answer is the same as for a sub nobody has, so the app learns nothing about who exists. At most <see cref="NotifyRules.MaxForeignRecipients"/> people per message (a hard cap, logged when hit); the limits of <see cref="NoticeDelivery"/> hold as for every app.
/// A client that is blocked gets 403 <c>app_disabled</c>. Only reads.
/// </summary>
[NoTool("a door for foreign apps, never a tool (TOOL-04)")]
public sealed class ResolveForeignNotice(ILogger<ResolveForeignNotice> log) : Service<ForeignAudienceAsk, DoorAnswer<NoticePlan>>
{
    public override ServiceInfo Info => ServiceInfo.Door(Op.Read);

    // the owner holds the first role of a standard client without a row; the others hold a row with a role the client still offers
    private static readonly string Sql = $"""
        select u.id, p.sub
        from oidc_apps a
        join users u on u.state = 'active' and u.hub_ended_at is null
        left join person_sub p on p.user_id = u.id
        where a.id = $1 and a.enabled and ($3::uuid is null or p.sub = $3)
          and (u.id = ({IssuerOwner.IdSql}) or exists (select 1 from oidc_roles r where r.app_id = a.id and r.user_id = u.id and r.role = any(a.roles) and ($2 <> 'admins' or r.role = a.roles[1])))
        order by u.id limit $4
        """;

    protected override async ValueTask<Result<DoorAnswer<NoticePlan>>> Run(Call<ForeignAudienceAsk> c)
    {
        var enabled = await c.Sql.QueryAsync("select enabled from oidc_apps where id = $1", r => r.GetBoolean(0), c.Ct, c.In.ClientId);
        if (enabled.Count == 0 || !enabled[0]) return DoorAnswer<NoticePlan>.No(ResolveNotice.Disabled);
        // no small cap of 50: every holder of a role gets the message, bounded only by what <see cref="NoticeDelivery"/> allows (20 messages an hour for the client, 5 an hour for a person). A hard cap of 500 stays so one call cannot hold the request for long; one more is read to see that it was hit, and that is logged.
        var read = await c.Sql.QueryAsync(Sql, r => new NoticeRecipient(r.GetGuid(0), r.IsDBNull(1) ? null : r.GetGuid(1).ToString()), c.Ct, c.In.ClientId, c.In.Audience, c.In.To, NotifyRules.MaxForeignRecipients + 1);
        var people = read.Count > NotifyRules.MaxForeignRecipients ? read.Take(NotifyRules.MaxForeignRecipients).ToList() : read;
        if (people.Count < read.Count) log.LogWarning("A message of a foreign app reached the cap of {Cap} people; the rest got nothing", NotifyRules.MaxForeignRecipients);
        return DoorAnswer<NoticePlan>.Yes(new NoticePlan(c.In.ClientId, people));
    }
}

using Base.Accounts;
using Base.Core;
using Base.Service;
using JulOS.Access;
using JulOS.Hub;

namespace JulOS.People;

/// <summary>
/// The "Undo" after the owner answered a request: the request waits again. An answer that let the person in takes that role away again (and ends their sessions in the app, as <c>SetAppRole</c> does); an answer that turned them away forgets the refusal, so the 24 hours do not run.
/// It only ever takes access away or leaves it, so no "Really?" is asked. The owner alone; the history gets <c>access.reopened</c>. The owner is not told of the request again.
/// </summary>
[NoTool("the administration of the people is not a tool (TOOL-04)")]
public sealed class ReopenAppRequest(AuditStore audit, TimeProvider clock) : Service<ReopenRequest, None>
{
    public override ServiceInfo Info => new(Op.Write, HubPermissions.Centre, Area.Admin);

    protected override async ValueTask<Result<None>> Run(Call<ReopenRequest> c)
    {
        if (!await AppRegistry.IsOwnerAsync(c.Tx, c.UserId, c.Ct)) return CentreErrors.OwnerOnly;
        if (await AccessStore.AppAsync(c.Tx, c.In.AppId, c.Ct) is not { } app) return CentreErrors.AppMissing;
        var name = (await c.Tx.QueryAsync("select name from users where id = $1 and state = 'active' and hub_ended_at is null", r => r.GetString(0), c.Ct, c.In.UserId)).FirstOrDefault();
        if (name is null) return CentreErrors.PersonMissing;
        if (c.In.WasAllowed)
        {
            if (await AppRegistry.SetRoleAsync(c.Tx, app.Id, c.In.UserId, null, c.Ct))
                await AppRegistry.EndAccessAsync(c.Tx, app.Id, c.In.UserId, clock.GetUtcNow(), c.Ct);
        }
        else await c.Tx.ExecAsync("delete from app_request_refusals where user_id = $1 and app_id = $2", c.Ct, c.In.UserId, app.Id);
        await c.Tx.ExecAsync("insert into app_requests (user_id, app_id, notified) values ($1, $2, true) on conflict (user_id, app_id) do nothing", c.Ct, c.In.UserId, app.Id);
        await audit.AddAsync(c.Tx, c.Caller.Name, "access.reopened", c.Client.Address, $"{name}: {app.Name}", c.Ct);
        return new None();
    }
}

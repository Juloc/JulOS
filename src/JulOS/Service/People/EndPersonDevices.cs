using Base.Accounts;
using Base.Core;
using Base.Service;
using JulOS.Hub;

namespace JulOS.People;

/// <summary>
/// The owner signs a person out: one device, or every one. The session rows are deleted (the cookie is worth nothing from then on, and the apps hear of it through the sweep of the ended sessions); "every one" also forgets the remembered devices (AUTH-18), so none comes back by a cookie.
/// The session of this very request is never ended here. The owner alone; the history of the person gets <c>session.ended</c>.
/// </summary>
[NoTool("the administration of the people is not a tool (TOOL-04)")]
public sealed class EndPersonDevices(AuditStore audit) : Service<SignOutDevices, int>
{
    public override ServiceInfo Info => new(Op.Write, HubPermissions.Centre, Area.Admin);

    protected override async ValueTask<Result<int>> Run(Call<SignOutDevices> c)
    {
        if (!await AppRegistry.IsOwnerAsync(c.Tx, c.UserId, c.Ct)) return CentreErrors.OwnerOnly;
        var name = (await c.Tx.QueryAsync("select name from users where id = $1", r => r.GetString(0), c.Ct, c.In.Person)).FirstOrDefault();
        if (name is null) return Error.NotFound("people.unknown", "No such person.");
        var ended = await c.Tx.ExecAsync("delete from sessions where user_id = $1 and ($2::uuid is null or id = $2) and id <> $3", c.Ct, c.In.Person, c.In.Session, c.Caller.SessionId);
        if (c.In.Session is null && c.In.Person != c.UserId) await c.Tx.ExecAsync("delete from remembered_devices where user_id = $1", c.Ct, c.In.Person);
        if (ended == 0) return c.In.Session is null ? 0 : Error.NotFound("persons.device_gone", "This device is not signed in (anymore).");
        await audit.AddAsync(c.Tx, name, "session.ended", c.Client.Address, c.Caller.Name, c.Ct);
        return ended;
    }
}

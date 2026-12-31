using Base.Accounts;
using Base.Core;
using Base.Service;

namespace JulOS.Hub;

/// <summary>
/// Hands the centre to another person (moved from <c>PUT /api/security/oidc/owner</c>): the one who has <c>admin</c> in every app. It changes only on purpose, never by itself. The new owner must be an active administrator of JulOS (the administration is for administrators,
/// SEC-03). Because the owner has admin in every app, the role of both people changes everywhere: their sessions in every app end (the logout tokens are queued in the same transaction) and the next sign-in carries the new role. The owner alone, a step that asks "Really?";
/// the history gets <c>oidc.owner.set</c> with the name of the new owner.
/// </summary>
[NoTool("the administration of the sign-in centre is not a tool (TOOL-04)")]
public sealed class SetCentreOwner(AuditStore audit, TimeProvider clock, OwnerMemory memory) : Service<Guid, None>
{
    public const string Purpose = "oidc.owner.set";

    public override ServiceInfo Info => new(Op.Write, HubPermissions.Centre, Area.Admin) { StepUp = Purpose };

    protected override async ValueTask<Result<None>> Run(Call<Guid> c)
    {
        if (!await AppRegistry.IsOwnerAsync(c.Tx, c.UserId, c.Ct)) return CentreErrors.OwnerOnly;
        if (c.In == c.UserId) return new None();
        var name = (await c.Tx.QueryAsync("select name from users where id = $1 and state = 'active' and hub_ended_at is null and 'admin' = any(roles)", r => r.GetString(0), c.Ct, c.In)).FirstOrDefault();
        if (name is null || !await AppRegistry.SetOwnerAsync(c.Tx, c.In, c.Ct)) return CentreErrors.Field("person", "hub.owner_target");
        var now = clock.GetUtcNow();
        foreach (var appId in await c.Tx.QueryAsync("select id from oidc_apps", r => r.GetGuid(0), c.Ct))
        {
            foreach (var person in new[] { c.UserId, c.In }) await AppRegistry.EndSessionsAsync(c.Tx, appId, person, "role_changed", now, c.Ct);
            await AppRegistry.TellAccessLostAsync(c.Tx, appId, c.UserId, now, c.Ct);          // the owner before keeps only the apps they have a role in
        }
        await audit.AddAsync(c.Tx, c.Caller.Name, "oidc.owner.set", c.Client.Address, name, c.Ct);
        memory.Set(c.In);
        return new None();
    }
}

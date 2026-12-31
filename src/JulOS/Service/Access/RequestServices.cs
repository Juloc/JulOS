using Base.Accounts;
using Base.Core;
using Base.Service;
using JulOS.Hub;

namespace JulOS.Access;

/// <summary>
/// The owner lets a person in who asked for access to an app (mode approval): the role is the owner's choice from the roles the app offers (the form suggests the default role), set in the same transaction that removes the request. A dangerous step (AUTH-15), the owner alone;
/// the history gets <c>access.approved</c> with the person, the app and the role. A request that is not there (answered by somebody else, or the person is gone) is "not found".
/// </summary>
[NoTool("the administration of the sign-in centre is not a tool (TOOL-04)")]
public sealed class ApproveAppRequest(AuditStore audit, TimeProvider clock) : Service<RequestDecision, None>
{
    public const string Purpose = "oidc.request.approve";

    public override ServiceInfo Info => new(Op.Write, HubPermissions.Centre, Area.Admin) { StepUp = Purpose };

    protected override Error? Validate(RequestDecision input) => string.IsNullOrEmpty(input.Role) || !IssuerRules.RoleOk(input.Role) ? CentreErrors.Field("role", "hub.role_unknown") : null;

    protected override async ValueTask<Result<None>> Run(Call<RequestDecision> c)
    {
        if (!await AppRegistry.IsOwnerAsync(c.Tx, c.UserId, c.Ct)) return CentreErrors.OwnerOnly;
        if (await AccessStore.AppAsync(c.Tx, c.In.AppId, c.Ct) is not { } app) return CentreErrors.AppMissing;
        if (!app.Roles.Contains(c.In.Role!)) return CentreErrors.Field("role", "hub.role_unknown");
        var name = (await c.Tx.QueryAsync("select name from users where id = $1 and state = 'active' and hub_ended_at is null", r => r.GetString(0), c.Ct, c.In.UserId)).FirstOrDefault();
        if (name is null || !await AccessStore.DropRequestAsync(c.Tx, c.In.UserId, c.In.AppId, c.Ct)) return AccessErrors.RequestMissing;
        // a person who was given a role meanwhile (an invitation) and now gets another: their sessions in the app end, as on the role page, so the app sees the new role at the next sign-in
        var had = (await c.Tx.QueryAsync("select true from oidc_roles where app_id = $1 and user_id = $2", r => r.GetBoolean(0), c.Ct, c.In.AppId, c.In.UserId)).Count > 0;
        if (await AppRegistry.SetRoleAsync(c.Tx, c.In.AppId, c.In.UserId, c.In.Role, c.Ct) && had)
            await AppRegistry.EndSessionsAsync(c.Tx, c.In.AppId, c.In.UserId, "role_changed", clock.GetUtcNow(), c.Ct);
        await audit.AddAsync(c.Tx, c.Caller.Name, "access.approved", c.Client.Address, $"{name}: {app.Name} = {c.In.Role}", c.Ct);
        return new None();
    }
}

/// <summary>The owner turns a request away: it is removed and the person gets nothing. They keep their account (the owner removes it among the people when they want to) and may ask again after 24 hours (<see cref="RequestAppAccess"/>; the time of the refusal is kept for that). Refusing takes nothing away from anybody, so no "Really?" is asked. History: <c>access.refused</c>.</summary>
[NoTool("the administration of the sign-in centre is not a tool (TOOL-04)")]
public sealed class RefuseAppRequest(AuditStore audit, TimeProvider clock) : Service<RequestDecision, None>
{
    public override ServiceInfo Info => new(Op.Write, HubPermissions.Centre, Area.Admin);

    protected override async ValueTask<Result<None>> Run(Call<RequestDecision> c)
    {
        if (!await AppRegistry.IsOwnerAsync(c.Tx, c.UserId, c.Ct)) return CentreErrors.OwnerOnly;
        var row = (await c.Tx.QueryAsync("select a.name, u.name from app_requests r join oidc_apps a on a.id = r.app_id join users u on u.id = r.user_id where r.app_id = $1 and r.user_id = $2", r => (App: r.GetString(0), User: r.GetString(1)), c.Ct, c.In.AppId, c.In.UserId)).FirstOrDefault();
        if (row.App is null || !await AccessStore.DropRequestAsync(c.Tx, c.In.UserId, c.In.AppId, c.Ct)) return AccessErrors.RequestMissing;
        await AccessStore.RememberRefusalAsync(c.Tx, c.In.UserId, c.In.AppId, clock.GetUtcNow(), c.Ct);
        await audit.AddAsync(c.Tx, c.Caller.Name, "access.refused", c.Client.Address, $"{row.User}: {row.App}", c.Ct);
        return new None();
    }
}

internal static class AccessErrors
{
    public static readonly Error RequestMissing = Error.NotFound("access.request_missing", "This request is not there (anymore).");
}

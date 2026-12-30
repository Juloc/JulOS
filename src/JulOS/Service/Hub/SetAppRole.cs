using Base.Accounts;
using Base.Core;
using Base.Service;

namespace JulOS.Hub;

/// <summary>
/// Gives, changes or takes away the role of a person in an app (moved from <c>PUT</c> and <c>DELETE /api/security/oidc/apps/{id}/roles/{userId}</c>); a role of null means "no access". The role must be one the app offers; the owner is given nothing (they have admin in every app); another
/// administrator of JulOS is a person like any other here (decision 18). A change applies with the next sign-in in the app, so the person's sessions in it end (the logout tokens are queued in the same transaction); a role taken away also tells the app that the access ended. A role given ends the person's waiting request for the app (the same transaction). The owner alone, with "Really?" (AUTH-15); the history gets
/// <c>oidc.role.set</c> or <c>oidc.role.remove</c>.
/// </summary>
[NoTool("the administration of the sign-in centre is not a tool (TOOL-04)")]
public sealed class SetAppRole(AuditStore audit, TimeProvider clock) : Service<AppRoleInput, None>
{
    public const string Purpose = "oidc.role";

    public override ServiceInfo Info => new(Op.Write, HubPermissions.Centre, Area.Admin) { StepUp = Purpose };

    protected override Error? Validate(AppRoleInput input) => input.Role is not null && !IssuerRules.RoleOk(input.Role) ? CentreErrors.Field("role", "hub.role_unknown") : null;

    protected override async ValueTask<Result<None>> Run(Call<AppRoleInput> c)
    {
        if (!await AppRegistry.IsOwnerAsync(c.Tx, c.UserId, c.Ct)) return CentreErrors.OwnerOnly;
        var app = (await c.Tx.QueryAsync(AppRegistry.AppsSql + AppRegistry.OneApp, AppRegistry.ReadApp, c.Ct, c.In.AppId)).FirstOrDefault();
        if (app is null) return CentreErrors.AppMissing;
        if (c.In.Role is { } role && !app.Roles.Contains(role)) return CentreErrors.Field("role", "hub.role_unknown");
        var person = (await c.Tx.QueryAsync(AppRegistry.PeopleSql, AppRegistry.ReadPerson, c.Ct)).FirstOrDefault(p => p.Id == c.In.UserId);
        if (person is null) return CentreErrors.PersonMissing;
        if (person.Owner) return CentreErrors.OwnerHasAdmin;
        // a role given here answers the person's waiting request for this app (else the request stays on the page of the app and a later "let in" would overwrite this role)
        if (c.In.Role is not null) await JulOS.Access.AccessStore.DropRequestAsync(c.Tx, c.In.UserId, c.In.AppId, c.Ct);
        if (!await AppRegistry.SetRoleAsync(c.Tx, c.In.AppId, c.In.UserId, c.In.Role, c.Ct)) return new None();
        if (c.In.Role is null) await AppRegistry.EndAccessAsync(c.Tx, c.In.AppId, c.In.UserId, clock.GetUtcNow(), c.Ct);
        else await AppRegistry.EndSessionsAsync(c.Tx, c.In.AppId, c.In.UserId, "role_changed", clock.GetUtcNow(), c.Ct);
        await audit.AddAsync(c.Tx, c.Caller.Name, c.In.Role is null ? "oidc.role.remove" : "oidc.role.set", c.Client.Address, c.In.Role is null ? $"{app.Name}: {person.Name}" : $"{app.Name}: {person.Name} = {c.In.Role}", c.Ct);
        return new None();
    }
}

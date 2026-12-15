using Base.Accounts;
using Base.Core;
using Base.Service;

namespace JulOS.Hub;

/// <summary>
/// Changes the name, the addresses and the roles of an app (moved from <c>PUT /api/security/oidc/apps/{id}</c>). A role the app no longer offers takes its assignments with it, and the people who had it are signed out of the app (the queue of logout tokens, in the
/// same transaction). The owner alone, with "Really?" (AUTH-15); the history gets <c>oidc.app.update</c>.
/// </summary>
[NoTool("the administration of the sign-in centre is not a tool (TOOL-04)")]
public sealed class UpdateApp(AuditStore audit, TimeProvider clock) : Service<AppChange, None>
{
    public const string Purpose = "oidc.app.update";

    public override ServiceInfo Info => new(Op.Write, HubPermissions.Centre, Area.Admin) { StepUp = Purpose };

    protected override Error? Validate(AppChange input)
    {
        var v = new Validator();
        AppRules.Clean(input.Input, v);
        return v.Error;
    }

    protected override async ValueTask<Result<None>> Run(Call<AppChange> c)
    {
        if (!await AppRegistry.IsOwnerAsync(c.Tx, c.UserId, c.Ct)) return CentreErrors.OwnerOnly;
        var app = AppRules.Clean(c.In.Input, new Validator());
        if (!AppRules.BackchannelAgainstIssuer(app, await IssuerAddress.ReadAsync(c.Tx, c.Ct))) return CentreErrors.Field("backchannel_uri", "hub.address");
        if (await AppRegistry.NameTakenAsync(c.Tx, app.Name, c.In.AppId, c.Ct)) return CentreErrors.Field("name", "hub.name_taken");
        if (await AppRegistry.UpdateAsync(c.Tx, c.In.AppId, app, c.Ct) is not { } dropped) return CentreErrors.AppMissing;
        foreach (var person in dropped) await AppRegistry.EndSessionsAsync(c.Tx, c.In.AppId, person, "role_removed", clock.GetUtcNow(), c.Ct);
        await audit.AddAsync(c.Tx, c.Caller.Name, "oidc.app.update", c.Client.Address, dropped.Count > 0 ? $"{app.Name} ({dropped.Count} role(s) dropped)" : app.Name, c.Ct);
        return new None();
    }
}

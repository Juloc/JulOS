using Base.Accounts;
using Base.Core;
using Base.Service;

namespace JulOS.Hub;

/// <summary>
/// Registers an app at the centre (moved from <c>POST /api/security/oidc/apps</c>): name, return addresses, the address for the back-channel logout and the roles the app offers. The input is checked first and EVERY wrong field is named at once (FORM-02); a wrong
/// request never asks for the proof. A step with a step-up whose proof is used up (AUTH-15, so every new app asks again), for the owner alone. The answer holds the secret of the app ONCE; the history gets <c>oidc.app.create</c> with the name, never the secret.
/// The app, the history line and the proof stand or fall in one transaction.
/// </summary>
[NoTool("the administration of the sign-in centre is not a tool (TOOL-04)")]
public sealed class RegisterApp(AuditStore audit, TimeProvider clock) : Service<AppInput, AppRegistered>
{
    public const string Purpose = "oidc.app.create";

    public override ServiceInfo Info => new(Op.Write, HubPermissions.Centre, Area.Admin) { StepUp = Purpose, SpendsProof = true, Secret = true };

    protected override Error? Validate(AppInput input)
    {
        var v = new Validator();
        AppRules.Clean(input, v);
        return v.Error;
    }

    protected override async ValueTask<Result<AppRegistered>> Run(Call<AppInput> c)
    {
        if (!await AppRegistry.IsOwnerAsync(c.Tx, c.UserId, c.Ct)) return CentreErrors.OwnerOnly;
        var app = AppRules.Clean(c.In, new Validator());
        if (!AppRules.BackchannelAgainstIssuer(app, await IssuerAddress.ReadAsync(c.Tx, c.Ct))) return CentreErrors.Field("backchannel_uri", "hub.address");
        if (await AppRegistry.NameTakenAsync(c.Tx, app.Name, null, c.Ct)) return CentreErrors.Field("name", "hub.name_taken");
        var made = await AppRegistry.CreateAsync(c.Tx, app, clock.GetUtcNow(), c.Ct);
        await audit.AddAsync(c.Tx, c.Caller.Name, "oidc.app.create", c.Client.Address, app.Name, c.Ct);
        return made;
    }
}

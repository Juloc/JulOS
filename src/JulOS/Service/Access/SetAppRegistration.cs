using Base.Accounts;
using Base.Core;
using Base.Service;
using JulOS.Hub;

namespace JulOS.Access;

/// <summary>
/// Sets how people come into an app (decision 28): the mode (invite, members, approval, open) and the default role. A mode that lets people in without the owner needs a role they can have (the owner's choice, or the app's lowest that is not <c>admin</c>), else the field says so.
/// The setting of the base for the installation is written in the same transaction as the most open mode of the apps (<see cref="AccessStore.SyncInstanceAsync"/>) and the base's memory told after it. The owner alone, with "Really?" (AUTH-15) (opening an app is giving access);
/// the history gets <c>access.mode</c> with the name of the app and the mode.
/// </summary>
[NoTool("the administration of the sign-in centre is not a tool (TOOL-04)")]
public sealed class SetAppRegistration(AuditStore audit, RegistrationPolicy policy) : Service<RegistrationInput, None>
{
    public const string Purpose = "oidc.registration";

    public override ServiceInfo Info => new(Op.Write, HubPermissions.Centre, Area.Admin) { StepUp = Purpose };

    protected override Error? Validate(RegistrationInput input) =>
        RegistrationModes.Clean(input.Mode) is null ? CentreErrors.Field("mode", "access.mode_bad") : null;

    protected override async ValueTask<Result<None>> Run(Call<RegistrationInput> c)
    {
        if (!await AppRegistry.IsOwnerAsync(c.Tx, c.UserId, c.Ct)) return CentreErrors.OwnerOnly;
        if (await AccessStore.AppAsync(c.Tx, c.In.AppId, c.Ct) is not { } app) return CentreErrors.AppMissing;
        var mode = RegistrationModes.Clean(c.In.Mode)!;
        var chosen = string.IsNullOrEmpty(c.In.DefaultRole) ? null : c.In.DefaultRole;
        if (chosen is not null && (!app.Roles.Contains(chosen) || RegistrationModes.IsAdmin(chosen))) return CentreErrors.Field("default_role", "access.role_bad");
        if (RegistrationModes.MembersInvite(mode) && RegistrationModes.DefaultRole(app.Roles, chosen) is null) return CentreErrors.Field("default_role", "access.no_default_role");
        await AccessStore.SetRegistrationAsync(c.Tx, app.Id, mode, chosen, c.Ct);
        var json = await AccessStore.SyncInstanceAsync(c.Tx, c.Ct);
        await audit.AddAsync(c.Tx, c.Caller.Name, "access.mode", c.Client.Address, $"{app.Name}: {mode}{(chosen is null ? "" : ", " + chosen)}", c.Ct);
        policy.Apply(json);
        return new None();
    }
}

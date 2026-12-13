using Base.Accounts;
using Base.Core;
using Base.Service;

namespace JulOS.Hub;

/// <summary>
/// Removes an app from the centre (moved from <c>DELETE /api/security/oidc/apps/{id}</c>) with its roles, codes, tokens and queued logout tokens; the app cannot sign anybody in any more. Block it first when its sessions must end (its logout tokens hang on the app and go with it,
/// as before). The owner alone, a step whose proof is used up; the history gets <c>oidc.app.delete</c> with the name.
/// </summary>
[NoTool("the administration of the sign-in centre is not a tool (TOOL-04)")]
public sealed class DeleteApp(AuditStore audit, RegistrationPolicy policy) : Service<Guid, None>
{
    public const string Purpose = "oidc.app.delete";

    public override ServiceInfo Info => new(Op.Write, HubPermissions.Centre, Area.Admin) { StepUp = Purpose, SpendsProof = true };

    protected override async ValueTask<Result<None>> Run(Call<Guid> c)
    {
        if (!await AppRegistry.IsOwnerAsync(c.Tx, c.UserId, c.Ct)) return CentreErrors.OwnerOnly;
        if (await AppRegistry.DeleteAsync(c.Tx, c.In, c.Ct) is not { } name) return CentreErrors.AppMissing;
        var json = await JulOS.Access.AccessStore.SyncInstanceAsync(c.Tx, c.Ct);          // the most open mode of the apps that remain (decision 29)
        await audit.AddAsync(c.Tx, c.Caller.Name, "oidc.app.delete", c.Client.Address, name, c.Ct);
        policy.Apply(json);
        return new None();
    }
}

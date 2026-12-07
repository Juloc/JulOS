using Base.Accounts;
using Base.Core;
using Base.Service;

namespace JulOS.Hub;

/// <summary>
/// A new secret for an app (moved from <c>POST /api/security/oidc/apps/{id}/secret</c>): the old one stops at once, the app has to be given the new one. The answer holds it ONCE (only its hash is stored); the history gets <c>oidc.app.secret</c> with the name of the app.
/// A step whose proof is used up, for the owner alone.
/// </summary>
[NoTool("the administration of the sign-in centre is not a tool (TOOL-04)")]
public sealed class NewAppSecret(AuditStore audit, TimeProvider clock) : Service<Guid, AppSecret>
{
    public const string Purpose = "oidc.app.secret";

    public override ServiceInfo Info => new(Op.Write, HubPermissions.Centre, Area.Admin) { StepUp = Purpose, SpendsProof = true, Secret = true };

    protected override async ValueTask<Result<AppSecret>> Run(Call<Guid> c)
    {
        if (!await AppRegistry.IsOwnerAsync(c.Tx, c.UserId, c.Ct)) return CentreErrors.OwnerOnly;
        if (await AppRegistry.NewSecretAsync(c.Tx, c.In, clock.GetUtcNow(), c.Ct) is not { } made) return CentreErrors.AppMissing;
        await audit.AddAsync(c.Tx, c.Caller.Name, "oidc.app.secret", c.Client.Address, made.Name, c.Ct);
        return new AppSecret(made.Name, made.Secret);
    }
}

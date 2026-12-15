using Base.Accounts;
using Base.Core;
using Base.Service;

namespace JulOS.Hub;

/// <summary>
/// Makes a new signing key (moved from <c>POST /api/security/oidc/keys/rotate</c>): the new key signs from now on; the old one cannot sign any more (its private part is deleted) but stays in <c>/oidc/jwks</c> for <see cref="IssuerKeys.Grace"/> (the lifetime of a token plus five minutes), so
/// every token it signed still checks at the apps, and in the database for <see cref="IssuerKeys.Keep"/> (for an <c>id_token_hint</c>). The way out when the active key cannot be opened (a wrong key file) is also this: a deliberate decision of the owner. The owner alone, with "Really?" (AUTH-15);
/// the history gets <c>oidc.key.rotate</c> with the id of the new key. Execute: the keys are cached in the server's memory and the store owns its connections (decision 11).
/// </summary>
[NoTool("the administration of the sign-in centre is not a tool (TOOL-04)")]
public sealed class RotateSigningKey(IssuerApps apps, IssuerKeys keys, AuditStore audit) : Service<None, KeyRotated>
{
    public const string Purpose = "oidc.key.rotate";

    public override ServiceInfo Info => new(Op.Execute, HubPermissions.Centre, Area.Admin) { StepUp = Purpose };

    protected override async ValueTask<Result<KeyRotated>> Run(Call<None> c)
    {
        if (!await apps.IsOwnerAsync(c.UserId, c.Ct)) return CentreErrors.OwnerOnly;
        var kid = await keys.RotateAsync(c.Ct);
        await audit.AddAsync(c.Caller.Name, "oidc.key.rotate", c.Client.Address, kid, c.Ct);
        return new KeyRotated(kid);
    }
}

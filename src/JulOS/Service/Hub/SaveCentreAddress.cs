using Base.Accounts;
using Base.Core;
using Base.Service;

namespace JulOS.Hub;

/// <summary>
/// Sets or clears the address of the centre, the setting <see cref="IssuerSettings.Key"/> (moved from <c>PUT</c> and <c>DELETE /api/security/oidc/issuer</c>). It is the <c>iss</c> of every token and the base of every address the apps know the centre by, so changing it
/// breaks every connected app until each one is changed too (decision 16): a decision of the owner, never a side effect. An empty value clears it, and the centre answers 503 until it is set again. The address is checked as <see cref="IssuerRules.CheckIssuer"/> wants it and stored in
/// that checked form. The owner alone, with "Really?" (AUTH-15); the history gets <c>oidc.issuer.set</c> (with the address) or <c>oidc.issuer.reset</c>.
/// </summary>
[NoTool("the administration of the sign-in centre is not a tool (TOOL-04)")]
public sealed class SaveCentreAddress(AuditStore audit) : Service<AddressInput, None>
{
    public const string Purpose = "oidc.issuer";

    public override ServiceInfo Info => new(Op.Write, HubPermissions.Centre, Area.Admin) { StepUp = Purpose };

    protected override Error? Validate(AddressInput input) =>
        string.IsNullOrWhiteSpace(input.Issuer) || IssuerRules.CheckIssuer(input.Issuer).Issuer is not null ? null : CentreErrors.Field("issuer", "hub.address");

    protected override async ValueTask<Result<None>> Run(Call<AddressInput> c)
    {
        if (!await AppRegistry.IsOwnerAsync(c.Tx, c.UserId, c.Ct)) return CentreErrors.OwnerOnly;
        if (string.IsNullOrWhiteSpace(c.In.Issuer))
        {
            await c.Tx.ExecAsync("delete from instance_settings where key = $1", c.Ct, IssuerSettings.Key);
            await audit.AddAsync(c.Tx, c.Caller.Name, "oidc.issuer.reset", c.Client.Address, null, c.Ct);
            return new None();
        }
        var address = IssuerRules.CheckIssuer(c.In.Issuer).Issuer!;
        await c.Tx.ExecAsync("insert into instance_settings (key, value) values ($1, to_jsonb($2::text)) on conflict (key) do update set value = excluded.value, updated_at = now()", c.Ct, IssuerSettings.Key, address);
        await audit.AddAsync(c.Tx, c.Caller.Name, "oidc.issuer.set", c.Client.Address, address, c.Ct);
        return new None();
    }
}

using Base.Accounts;
using Base.Core;
using Base.Service;

namespace JulOS.Hub;

/// <summary>
/// Blocks or unblocks an app (moved from <c>PUT /api/security/oidc/apps/{id}/enabled</c>). A blocked app gets no code and no token any more, and its running sessions are ended (the logout tokens are queued in the same transaction). The owner alone, with "Really?" (AUTH-15);
/// the history gets <c>oidc.app.disable</c> or <c>oidc.app.enable</c>.
/// </summary>
[NoTool("the administration of the sign-in centre is not a tool (TOOL-04)")]
public sealed class SetAppEnabled(AuditStore audit, TimeProvider clock) : Service<AppEnabled, None>
{
    public const string Purpose = "oidc.app.enabled";

    public override ServiceInfo Info => new(Op.Write, HubPermissions.Centre, Area.Admin) { StepUp = Purpose };

    protected override async ValueTask<Result<None>> Run(Call<AppEnabled> c)
    {
        if (!await AppRegistry.IsOwnerAsync(c.Tx, c.UserId, c.Ct)) return CentreErrors.OwnerOnly;
        if (await AppRegistry.SetEnabledAsync(c.Tx, c.In.AppId, c.In.Enabled, c.Ct) is not { } name) return CentreErrors.AppMissing;
        if (!c.In.Enabled) await AppRegistry.EndSessionsAsync(c.Tx, c.In.AppId, null, "app_disabled", clock.GetUtcNow(), c.Ct);
        await audit.AddAsync(c.Tx, c.Caller.Name, c.In.Enabled ? "oidc.app.enable" : "oidc.app.disable", c.Client.Address, name, c.Ct);
        return new None();
    }
}

using Base.Core;
using Base.Service;

namespace JulOS.Hub;

/// <summary>
/// The facts about the person for an access token (<c>/oidc/userinfo</c>; moved from <c>OidcService.UserInfoAsync</c>). The token is the proof: it is read only from the header <c>Authorization: Bearer</c> by the door (never from the address, which lands in logs).
/// It is refused when it is not valid any more: expired, session ended, app blocked, role taken away. Public: no session. Execute: see <see cref="ReadDiscovery"/>.
/// </summary>
[NoTool("the sign-in centre is not a tool (TOOL-04)")]
public sealed class ReadUserInfo(IssuerCentre centre, IssuerApps apps, IssuerFlow flow, TimeProvider clock) : Service<string?, UserInfo>
{
    public override ServiceInfo Info => ServiceInfo.Public(Op.Execute);

    protected override async ValueTask<Result<UserInfo>> Run(Call<string?> c)
    {
        if (await centre.StateAsync(c.Ct) is not { Ready: true }) return Unavailable.Error;
        if (c.In is not { Length: > 0 and <= 200 } token) return Error.Unauthorized("invalid_token", "The token is not valid.");
        var invalid = Error.Unauthorized("invalid_token", "The token is not valid.");
        if (await flow.FindAccessTokenAsync(IssuerRules.Hash(token), clock.GetUtcNow(), c.Ct) is not { } t) return invalid;
        if (await apps.FindAsync(t.AppId, c.Ct) is not { Enabled: true } app) return invalid;
        if (await flow.SessionAsync(t.SessionId, c.Ct) is not { } s || s.UserId != t.UserId) return invalid;
        if (await apps.RoleOfAsync(app, s.UserId, c.Ct) is not { } role) return invalid;
        return new UserInfo(s.Sub.ToString(), t.Scope.Split(' ').Contains(IssuerRules.Profile) ? s.UserName : null, role);
    }
}

using Base.Core;
using Base.Service;

namespace JulOS.Hub;

/// <summary>
/// The facts about the person for an access token (<c>/oidc/userinfo</c>; moved from <c>OidcService.UserInfoAsync</c>). The token is the proof: it is read only from the header <c>Authorization: Bearer</c> by the door (never from the address, which lands in logs).
/// It is refused when it is not valid any more: expired, session ended, app blocked, role taken away. A standard client's access token is a signed JWT: its signature, issuer, type and lifetime are checked here too, then its row (by the <c>jti</c>) is looked up like the row of an opaque token,
/// so a revoked family stops it. The role claims come only with the scope <c>roles</c> for a standard client; a base app always gets <c>role</c>. Public: no session. Execute: see <see cref="ReadDiscovery"/>.
/// </summary>
[NoTool("the sign-in centre is not a tool (TOOL-04)")]
public sealed class ReadUserInfo(IssuerCentre centre, IssuerApps apps, IssuerFlow flow, IssuerKeys keys, TimeProvider clock) : Service<string?, UserInfo>
{
    public override ServiceInfo Info => ServiceInfo.Public(Op.Execute);

    protected override async ValueTask<Result<UserInfo>> Run(Call<string?> c)
    {
        if (await centre.StateAsync(c.Ct) is not { Ready: true, Issuer: { } issuer }) return Unavailable.Error;
        var invalid = Error.Unauthorized("invalid_token", "The token is not valid.");
        if (c.In is not { Length: > 0 and <= 4096 } token) return invalid;
        string hash;
        string? audience = null;
        if (token.Contains('.'))
        {
            // the signed access token of a standard client: checked as an app checks it (JWKS), then looked up by its jti
            try
            {
                if (await IssuerTokens.ReadAccessTokenAsync(token, issuer, await keys.ValidationKeysAsync(c.Ct)) is not { } jwt || IssuerTokens.Claim(jwt, "jti") is not { Length: > 0 } jti) return invalid;
                audience = IssuerTokens.Audience(jwt);
                hash = IssuerRules.Hash(jti);
            }
            catch (IssuerKeysUnusableException) { return Unavailable.Error; }
        }
        else if (token.Length > 200) return invalid;
        else hash = IssuerRules.Hash(token);
        if (await flow.FindAccessTokenAsync(hash, clock.GetUtcNow(), c.Ct) is not { } t) return invalid;
        if (await apps.FindAsync(t.AppId, c.Ct) is not { Enabled: true } app) return invalid;
        if (audience is not null && audience != app.ClientId) return invalid;
        if (await flow.SessionAsync(t.SessionId, c.Ct) is not { } s || s.UserId != t.UserId) return invalid;
        if (await apps.RoleOfAsync(app, s.UserId, c.Ct) is not { } role) return invalid;
        var scopes = t.Scope.Split(' ');
        var withRoles = scopes.Contains(IssuerRules.Roles);
        return new UserInfo(s.Sub.ToString(), scopes.Contains(IssuerRules.Profile) ? s.UserName : null, app.Standard && !withRoles ? null : role, withRoles ? await apps.RoleSetAsync(app.Id, role, c.Ct) : null);
    }
}

using Base.Core;
using Base.Service;

namespace JulOS.Hub;

/// <summary>
/// Reads what a request to end the session says (<c>/oidc/end-session</c>; moved from <c>OidcService.ReadHintAsync</c> and <c>BackLinkAsync</c>). The <c>id_token_hint</c> counts only when WE signed it, for an app we know that is on (a broken token, or the token of a blocked app, is just no hint: the question page asks and the browser ends on the page "signed out"). The link "back to the app"
/// after the sign-out without a valid hint is offered only when the app (<c>client_id</c>) is active and has EXACTLY ONE address entered for after the sign-out; it is always the entered address, never something from the request, and the client id is public, so the link
/// tells nothing secret. Public: the app sends the browser here with no session of ours. Execute: see <see cref="ReadDiscovery"/>.
/// </summary>
[NoTool("the sign-in centre is not a tool (TOOL-04)")]
public sealed class ReadSignOut(IssuerCentre centre, IssuerApps apps, IssuerKeys keys) : Service<SignOutQuery, SignOutLook>
{
    public override ServiceInfo Info => ServiceInfo.Public(Op.Execute);

    protected override async ValueTask<Result<SignOutLook>> Run(Call<SignOutQuery> c)
    {
        SignOutHint? hint = null;
        // only a request that brings a hint needs the keys of the centre; a stored key that cannot be read must never make the page "signed out" (a page for people) fail, so any failure here is just no hint
        if (!string.IsNullOrEmpty(c.In.IdTokenHint))
        {
            try
            {
                if (await centre.StateAsync(c.Ct) is { Ready: true, Issuer: { } issuer })
                {
                    var jwt = await IssuerTokens.ReadHintAsync(c.In.IdTokenHint, issuer, await keys.ValidationKeysAsync(c.Ct));
                    if (jwt is not null && IssuerTokens.Audience(jwt) is { } clientId && IssuerTokens.Claim(jwt, "sub") is { } sub && await apps.FindByClientIdAsync(clientId, c.Ct) is { Enabled: true } app)
                        hint = new SignOutHint(app, sub, IssuerTokens.Claim(jwt, "sid"));
                }
            }
            catch (Exception e) when (e is not OperationCanceledException) { /* a broken token or a key that cannot be read is just no hint */ }
        }
        if (c.In.ClientId is not null && await apps.FindByClientIdAsync(c.In.ClientId, c.Ct) is { Enabled: true, PostLogoutUris: { Length: 1 } one } back)
            return new SignOutLook(hint, back.Name, one[0]);
        return new SignOutLook(hint, null, null);
    }
}

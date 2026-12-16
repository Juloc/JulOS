using Base.Core;
using Base.Service;

namespace JulOS.Hub;

/// <summary>
/// The first check of a request to <c>/oidc/authorize</c> (moved from <c>OidcService.AuthorizeAsync</c>, steps 1 and 2). Public: the app is not signed in here, the person is not known yet. The answer says whether the app and its return address can be trusted
/// (<see cref="AuthorizeCheck.BadClient"/> is an error page and NO redirect, the same for an unknown app, a blocked app and an address that is not entered exactly), or gives an error for the checked return address, or the request as the one safe flow
/// (code with PKCE S256) wants it. Execute: the stores of the centre own their connections (decision 11).
/// </summary>
[NoTool("the sign-in centre is not a tool (TOOL-04)")]
public sealed class CheckAuthorizeRequest(IssuerCentre centre, IssuerApps apps) : Service<AuthorizeInput, AuthorizeCheck>
{
    public override ServiceInfo Info => ServiceInfo.Public(Op.Execute);

    protected override async ValueTask<Result<AuthorizeCheck>> Run(Call<AuthorizeInput> c)
    {
        var q = c.In;
        if (await centre.StateAsync(c.Ct) is not { Ready: true, Issuer: { } issuer }) return new AuthorizeCheck.Unavailable();

        // 1. the app and the address; from here on the return address is trusted, before that nothing may go there
        var app = await apps.FindByClientIdAsync(q.ClientId, c.Ct);
        if (app is not { Enabled: true } || q.RedirectUri is null || !app.RedirectUris.Contains(q.RedirectUri, StringComparer.Ordinal)) return new AuthorizeCheck.BadClient();
        var back = q.RedirectUri;
        Result<AuthorizeCheck> Fail(string code, string text) => new AuthorizeCheck.Error(back, code, text, IssuerRules.OpaqueOk(q.State) ? q.State : null, issuer);

        // 2. the shape of the request
        if (q.ResponseType != "code") return Fail("unsupported_response_type", "Only response_type=code.");
        // The answer always comes as the query of the address. Microsoft's handler asks for form_post by default but takes the answer this way too; a form to the app would not pass the server's content policy (form-action 'self') anyway. No fragment, no JWT.
        if (q.ResponseMode is not (null or "query" or "form_post")) return Fail("invalid_request", "response_mode: query.");
        if (!IssuerRules.OpaqueOk(q.State)) return Fail("invalid_request", "state is required (at most 512 characters).");
        if (q.Nonce is not null && !IssuerRules.OpaqueOk(q.Nonce)) return Fail("invalid_request", "nonce is not valid.");
        if (IssuerRules.GrantedScopes(q.Scope, app.Standard) is not { } scopes) return Fail("invalid_scope", "scope must contain openid.");
        if (q.CodeChallengeMethod != "S256" || !IssuerRules.ChallengeOk(q.CodeChallenge)) return Fail("invalid_request", "PKCE is required: code_challenge with code_challenge_method=S256.");
        if (q.Prompt is not null && q.Prompt is not ("none" or "login")) return Fail("invalid_request", "prompt: none or login.");
        TimeSpan? maxAge = null;
        if (q.MaxAge is not null)
        {
            if (!int.TryParse(q.MaxAge, out var seconds) || seconds < 0) return Fail("invalid_request", "max_age is not valid.");
            maxAge = TimeSpan.FromSeconds(seconds);
        }
        return new AuthorizeCheck.Valid(app.Id, app.Name, app.ClientId, back, q.State!, q.Nonce, scopes, q.CodeChallenge!, maxAge, q.Prompt == "none", q.Prompt == "login", issuer);
    }
}

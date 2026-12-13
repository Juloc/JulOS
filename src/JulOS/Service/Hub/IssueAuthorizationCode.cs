using Base.Accounts;
using Base.Core;
using Base.Service;

namespace JulOS.Hub;

/// <summary>
/// The second half of an authorize request (moved from <c>OidcService.AuthorizeAsync</c>, steps 3 to 5): a request that passed <see cref="CheckAuthorizeRequest"/> and a person who is signed in. Is their last proof young enough for <c>max_age</c> and <c>prompt=login</c>?
/// Has the person a role in the app (no role, no code)? Then the code is made (60 seconds, single use, only its hash is stored) and the address to go on to is given, with code, state and <c>iss</c>. For <c>prompt=none</c> a failure is an error to the app instead
/// of a page. Any signed-in person may ask; what they get is decided by their role in THE APP, so the permission is the session (SEC-03). Execute: see <see cref="ReadDiscovery"/>.
/// </summary>
[NoTool("the sign-in centre is not a tool (TOOL-04)")]
public sealed class IssueAuthorizationCode(IssuerCentre centre, IssuerApps apps, IssuerFlow flow, TimeProvider clock) : Service<AuthorizeCheck.Valid, AuthorizeIssue>
{
    /// <summary>A proof younger than this always counts as fresh, whatever <c>max_age</c> says (else the person would go round in a circle: the page asks again right after the confirmation).</summary>
    public static readonly TimeSpan FreshWindow = TimeSpan.FromSeconds(30);

    public override ServiceInfo Info => new(Op.Execute, Permissions.Session);

    protected override async ValueTask<Result<AuthorizeIssue>> Run(Call<AuthorizeCheck.Valid> c)
    {
        var v = c.In;
        if (await centre.StateAsync(c.Ct) is not { Ready: true, Issuer: { } issuer }) return Unavailable.Error;
        string Failure(string code, string text) => IssuerRules.WithQuery(v.RedirectUri, ("error", code), ("error_description", text), ("state", v.State), ("iss", issuer));

        if (await flow.SessionAsync(c.Caller.SessionId, c.Ct) is not { } session || session.UserId != c.UserId) return Error.Unauthorized();
        var limit = v.Login ? TimeSpan.Zero : v.MaxAge;
        if (limit is { } l && clock.GetUtcNow() - session.AuthTime > (l < FreshWindow ? FreshWindow : l))
            return v.Silent ? new AuthorizeIssue.Error(Failure("login_required", "The sign-in is too long ago.")) : new AuthorizeIssue.NeedProof();

        // no role, no token
        if (await apps.FindAsync(v.AppId, c.Ct) is not { Enabled: true } app) return Error.NotFound();
        if (await apps.RoleOfAsync(app, session.UserId, c.Ct) is null)
            return v.Silent ? new AuthorizeIssue.Error(Failure("access_denied", "No access to this app.")) : new AuthorizeIssue.NoAccess();

        var code = IssuerRules.NewCode();
        await flow.IssueCodeAsync(IssuerRules.Hash(code), app.Id, session.UserId, c.Caller.SessionId, v.RedirectUri, v.CodeChallenge, v.Nonce, string.Join(' ', v.Scopes), session.AuthTime, clock.GetUtcNow() + IssuerRules.CodeLifetime, c.Ct);
        return new AuthorizeIssue.Issued(IssuerRules.WithQuery(v.RedirectUri, ("code", code), ("state", v.State), ("iss", issuer)));
    }
}

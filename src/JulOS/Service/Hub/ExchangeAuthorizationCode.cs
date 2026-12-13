using Base.Accounts;
using Base.Core;
using Base.Service;
using Base.Data;
using Microsoft.IdentityModel.Tokens;
using Npgsql;

namespace JulOS.Hub;

/// <summary>
/// The token call of the sign-in centre (<c>POST /oidc/token</c>; moved from <c>OidcService.ExchangeAsync</c>): the app logs in with its secret (Basic or form, already read by the door), gives the code, the return address and the PKCE verifier, and gets the ID token
/// and an access token. A refusal is DATA, not an <see cref="Error"/>: the protocol (RFC 6749) fixes its status and its code, so the answer of this service is always a <see cref="TokenResult"/>, and the descriptions never reveal whether an app exists.
/// Public: the app has no session; the proof is its secret, the code and PKCE. Execute, and this is why: redeeming, the grant and the access token are ONE transaction of the flow store, and a code that is refused must STAY used up, which a write service
/// (rolled back on an error) could not do; the stores of the centre own their connections (decision 11).
/// </summary>
[NoTool("the sign-in centre is not a tool (TOOL-04)")]
public sealed class ExchangeAuthorizationCode(IssuerCentre centre, IssuerApps apps, IssuerFlow flow, NpgsqlDataSource db, IssuerKeys keys, AuditStore audit, TimeProvider clock, ILogger<ExchangeAuthorizationCode> log) : Service<TokenInput, TokenResult>
{
    private static readonly KeyedLock CodeLocks = new();

    // an unknown app still costs a hash comparison (same time), and its error is the same as for a wrong secret
    private static readonly string DummyHash = IssuerRules.Hash("dummy");

    public override ServiceInfo Info => ServiceInfo.Public(Op.Execute);

    private static Result<TokenResult> Err(int status, string code, string text) => new TokenResult(status, code, text);

    protected override async ValueTask<Result<TokenResult>> Run(Call<TokenInput> c)
    {
        var q = c.In;
        if (await centre.StateAsync(c.Ct) is not { Ready: true, Issuer: { } issuer }) return Err(503, "temporarily_unavailable", "Signing in through JulOS is not set up.");

        var app = await apps.FindByClientIdAsync(q.ClientId, c.Ct);
        var secretOk = IssuerRules.SecretMatches(q.Secret, app?.SecretHash ?? DummyHash);
        if (app is not { Enabled: true } || !secretOk) return Err(401, "invalid_client", "The login of the app failed.");

        if (q.GrantType != "authorization_code") return Err(400, "unsupported_grant_type", "Only authorization_code.");
        if (q.Code is not { Length: > 0 and <= 200 }) return Err(400, "invalid_request", "code is missing.");
        var now = clock.GetUtcNow();
        var codeHash = IssuerRules.Hash(q.Code);

        // simultaneous presentations of the same code wait here in memory, not with a database connection on the row lock (pool, see KeyedLock); the row stays the safeguard
        using var codeTurn = await CodeLocks.AcquireAsync(codeHash, c.Ct);
        await using var tx = await SqlTx.BeginAsync(db, c.Ct);
        var row = await IssuerFlow.BeginRedeemAsync(tx, codeHash, app.Id, now, c.Ct);
        if (row is null)
        {
            await tx.DisposeAsync();          // nothing was redeemed: give the connection back before the next statements
            // used before? then somebody presented it twice: what came of it is revoked (a simultaneous second presentation waited here until the first was done)
            if (await flow.RevokeReusedCodeAsync(codeHash, app.Id, now, c.Ct))
            {
                log.LogWarning("OIDC: a code of {App} was presented a second time, the session that came of it is ended.", app.Name);
                await AuditAsync("oidc", "oidc.code_reused", app.Name);
            }
            return Err(400, "invalid_grant", "The code is not valid (any more).");
        }
        // from here on the code is used up: when it is refused it stays so (commit); on a failure of the server (no commit) it is valid again
        async Task<Result<TokenResult>> Burn(string text) { await tx.CommitAsync(c.Ct); return Err(400, "invalid_grant", text); }
        if (q.RedirectUri is null || !string.Equals(q.RedirectUri, row.RedirectUri, StringComparison.Ordinal) || !IssuerRules.VerifierMatches(q.Verifier, row.CodeChallenge))
            return await Burn("redirect_uri or code_verifier do not match.");

        // the session must still be valid and the person must still have a role (the code is seconds old, but both can have changed)
        var session = await flow.SessionAsync(row.SessionId, c.Ct);
        if (session is null || session.UserId != row.UserId) return await Burn("The session at JulOS is not valid any more.");
        if (await apps.RoleOfAsync(app, session.UserId, c.Ct) is not { } role) return await Burn("No access to this app.");

        SecurityKey signing;
        try { signing = await keys.ActiveAsync(c.Ct); }
        catch (IssuerKeysUnusableException) { return Err(503, "temporarily_unavailable", "Signing in through JulOS is not set up."); }
        var sid = await IssuerFlow.UpsertGrantAsync(tx, row.SessionId, app.Id, session.UserId, session.Sub, session.UserName, now, c.Ct);
        var withProfile = row.Scope.Split(' ').Contains(IssuerRules.Profile);
        var idToken = IssuerTokens.CreateIdToken(new IdTokenClaims(issuer, app.ClientId, session.Sub.ToString(), sid, now, row.AuthTime, row.Nonce, withProfile ? session.UserName : null, role, session.Strength),
            signing, IssuerRules.TokenLifetime);

        var access = IssuerRules.NewCode();
        await IssuerFlow.AddAccessTokenAsync(tx, IssuerRules.Hash(access), app.Id, session.UserId, row.SessionId, codeHash, row.Scope, now + IssuerRules.TokenLifetime, c.Ct);
        await tx.CommitAsync(c.Ct);
        return new TokenResult(200, Body: new TokenBody(access, idToken, (int)IssuerRules.TokenLifetime.TotalSeconds, row.Scope));
    }

    private async Task AuditAsync(string user, string evt, string? detail)
    {
        try { await audit.AddAsync(user, evt, null, detail, CancellationToken.None); }
        catch (Exception e) { log.LogError(e, "The security history could not be written"); }
    }
}

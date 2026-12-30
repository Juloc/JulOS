using Base.Accounts;
using Base.Core;
using Base.Data;
using Base.Service;
using Npgsql;

namespace JulOS.Hub;

/// <summary>
/// The refresh call of the sign-in centre (<c>POST /oidc/token</c> with <c>grant_type=refresh_token</c>; decision 124): a standard client logs in with its secret and gives the refresh token it holds. The token is used up and a new one of the same family comes with new
/// tokens (rotation). A token that was used before and comes back ends the whole family (RFC 9700, 4.14: somebody holds a copy), and the session of the app with it. At EVERY refresh the access is checked again: the client is on, the session of JulOS is valid and the person
/// still has a role in the app; when not, the family ends. A refusal is data (a <see cref="TokenResult"/>), as for the exchange of a code; a base app has no refresh tokens and is refused as an unknown grant. Public: the proof is the client's secret and the token. Execute, for the reason
/// the exchange is: a refused token must stay used or gone, which a write service (rolled back on an error) could not do.
/// </summary>
[NoTool("the sign-in centre is not a tool (TOOL-04)")]
public sealed class RefreshAccessToken(IssuerCentre centre, IssuerApps apps, IssuerFlow flow, NpgsqlDataSource db, TokenMint mint, AuditStore audit, TimeProvider clock, ILogger<RefreshAccessToken> log) : Service<TokenInput, TokenResult>
{
    private static readonly KeyedLock Turns = new();
    private static readonly string DummyHash = IssuerRules.Hash("dummy");

    public override ServiceInfo Info => ServiceInfo.Public(Op.Execute);

    private static Result<TokenResult> Err(int status, string code, string text) => new TokenResult(status, code, text);

    private static Result<TokenResult> Gone() => Err(400, "invalid_grant", "The refresh token is not valid (any more).");

    protected override async ValueTask<Result<TokenResult>> Run(Call<TokenInput> c)
    {
        var q = c.In;
        if (await centre.StateAsync(c.Ct) is not { Ready: true, Issuer: { } issuer }) return Err(503, "temporarily_unavailable", "Signing in through JulOS is not set up.");

        var app = await apps.FindByClientIdAsync(q.ClientId, c.Ct);
        var secretOk = IssuerRules.SecretMatches(q.Secret, app?.SecretHash ?? DummyHash);
        if (app is not { Enabled: true } || !secretOk) return Err(401, "invalid_client", "The login of the app failed.");
        if (!app.Standard || q.GrantType != "refresh_token") return Err(400, "unsupported_grant_type", "Only authorization_code.");
        if (q.RefreshToken is not { Length: > 0 and <= 200 }) return Err(400, "invalid_request", "refresh_token is missing.");
        var now = clock.GetUtcNow();
        var hash = IssuerRules.Hash(q.RefreshToken);

        using var turn = await Turns.AcquireAsync(hash, c.Ct);          // two presentations of the same token at once wait here; the row's atomic update stays the safeguard
        if (await flow.FindRefreshAsync(hash, app.Id, c.Ct) is not { } row) return Gone();
        if (row.UsedAt is not null)
        {
            await flow.RevokeFamilyAsync(row.Family, app.Id, row.SessionId, logout: true, now, c.Ct);
            log.LogWarning("OIDC: a used refresh token of {App} was presented again, its family and the session of the app are ended.", app.Name);
            await AuditAsync("oidc.refresh_reused", app.Name);
            return Gone();
        }
        if (row.ExpiresAt <= now) { await flow.RevokeFamilyAsync(row.Family, app.Id, row.SessionId, logout: false, now, c.Ct); return Gone(); }

        // the access is checked again: the session must be valid and the person must still have a role (either may have gone since the last token)
        var session = await flow.SessionAsync(row.SessionId, c.Ct);
        if (session is null || session.UserId != row.UserId || await apps.RoleOfAsync(app, row.UserId, c.Ct) is not { } role)
        {
            await flow.RevokeFamilyAsync(row.Family, app.Id, row.SessionId, logout: false, now, c.Ct);
            return Err(400, "invalid_grant", "No access to this app any more.");
        }

        // a narrower scope may be asked for (RFC 6749, 6); never a wider one
        var granted = row.Scope.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        var asked = q.Scope is null ? granted : q.Scope.Split(' ', StringSplitOptions.RemoveEmptyEntries).Distinct().ToArray();
        if (asked.Length == 0 || asked.Any(s => !granted.Contains(s))) return Err(400, "invalid_scope", "The scope is wider than the one the token was given for.");

        await using var tx = await SqlTx.BeginAsync(db, c.Ct);
        if (!await IssuerFlow.UseRefreshAsync(tx, hash, now, c.Ct))
        {
            await tx.DisposeAsync();
            await flow.RevokeFamilyAsync(row.Family, app.Id, row.SessionId, logout: true, now, c.Ct);          // lost the race to another presentation of the same token: that is a reuse
            return Gone();
        }
        if (!await IssuerFlow.HoldSessionAsync(tx, row.SessionId, c.Ct)) return Gone();
        var sid = await IssuerFlow.UpsertGrantAsync(tx, row.SessionId, app.Id, session.UserId, session.Sub, session.UserName, now, c.Ct);
        MintedTokens tokens;
        try { tokens = await mint.MintAsync(tx, app, issuer, session, row.SessionId, role, asked, sid, null, row.AuthTime, now, IssuerFlow.FamilyKey(row.Family), c.Ct); }
        catch (IssuerKeysUnusableException) { return Err(503, "temporarily_unavailable", "Signing in through JulOS is not set up."); }
        var next = await IssuerFlow.AddRefreshAsync(tx, row.Family, app.Id, session.UserId, row.SessionId, row.Scope, row.AuthTime, now, c.Ct);
        await tx.CommitAsync(c.Ct);
        return new TokenResult(200, Body: new TokenBody(tokens.AccessToken, tokens.IdToken, (int)IssuerRules.TokenLifetime.TotalSeconds, string.Join(' ', asked), next));
    }

    private async Task AuditAsync(string evt, string? detail)
    {
        try { await audit.AddAsync("oidc", evt, null, detail, CancellationToken.None); }
        catch (Exception e) { log.LogError(e, "The security history could not be written"); }
    }
}

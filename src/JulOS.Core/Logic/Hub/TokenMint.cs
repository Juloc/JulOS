using Base.Data;
using Microsoft.IdentityModel.Tokens;

namespace JulOS.Hub;

/// <summary>The tokens one grant of the centre makes: the ID token and the access token (opaque for a base app, a signed JWT for a standard client).</summary>
public sealed record MintedTokens(string IdToken, string AccessToken);

/// <summary>
/// Makes the ID token and the access token of one grant, for the exchange of a code and for a refresh alike (nothing is built twice, C-14). It signs with the key of the client's algorithm, writes the claims the client is due (a base app: <c>role</c> always, as before;
/// a standard client: <c>role</c>, <c>entitlements</c> and <c>mat_quotas</c> only with the scope <c>roles</c>, decision 124) and stores the access token's row in the caller's transaction, so it can be revoked. Whether the person may have it is decided by the caller.
/// </summary>
public sealed class TokenMint(IssuerApps apps, IssuerKeys keys)
{
    /// <summary>
    /// Makes both tokens. <paramref name="group"/> is what the access token is filed under (the hash of the code, or the key of the refresh family). Throws <see cref="IssuerKeysUnusableException"/> when the key cannot be opened (nothing is stored then).
    /// </summary>
    public async Task<MintedTokens> MintAsync(SqlTx tx, IssuerApp app, string issuer, IssuerSession session, Guid sessionId, string role, string[] scopes, string sid, string? nonce, DateTimeOffset authTime, DateTimeOffset now, string group, CancellationToken ct)
    {
        SecurityKey signing = await keys.ActiveAsync(app.Alg, ct);
        var withRoles = scopes.Contains(IssuerRules.Roles);
        // a base app has always had `role`; a standard client gets role claims only for the scope that asks for them
        var roleClaim = app.Standard && !withRoles ? null : role;
        var set = withRoles ? await apps.RoleSetAsync(app.Id, role, ct) : null;
        var scope = string.Join(' ', scopes);
        // only the apps of the family hear what the person set (decision 165), as with the other claims of the family
        var look = app.Standard ? null : await PersonLook.ReadAsync(tx, session.UserId, ct);
        var idToken = IssuerTokens.CreateIdToken(new IdTokenClaims(issuer, app.ClientId, session.Sub.ToString(), sid, now, authTime, nonce, scopes.Contains(IssuerRules.Profile) ? session.UserName : null, roleClaim, session.Strength, set, look),
            signing, IssuerRules.TokenLifetime);

        string access, hash;
        if (app.Standard)
        {
            var jti = IssuerRules.NewJti();
            access = IssuerTokens.CreateAccessToken(new AccessTokenClaims(issuer, app.ClientId, session.Sub.ToString(), sid, now, scope, jti, roleClaim, set), signing, IssuerRules.TokenLifetime);
            hash = IssuerRules.Hash(jti);          // userinfo finds the row by the jti of a signed token
        }
        else { access = IssuerRules.NewCode(); hash = IssuerRules.Hash(access); }
        await IssuerFlow.AddAccessTokenAsync(tx, hash, app.Id, session.UserId, sessionId, group, scope, now + IssuerRules.TokenLifetime, ct);
        return new MintedTokens(idToken, access);
    }
}

using System.Text;
using System.Text.Json;
using Microsoft.IdentityModel.JsonWebTokens;
using Microsoft.IdentityModel.Tokens;

namespace JulOS.Hub;

/// <summary>What the scope <c>roles</c> adds to a token beyond <c>role</c>: the permission keys the person's role holds in that app and the quotas it has (key to a number, null for no limit; none exist yet).</summary>
public sealed record RoleSet(string[] Entitlements, IReadOnlyDictionary<string, long?> Quotas)
{
    public static readonly RoleSet Empty = new([], new Dictionary<string, long?>());
}

/// <summary>
/// What an ID token says (the claims the connected apps read: <c>sub</c> is the id the apps know the person by, <c>role</c> the person's role in that app). A base app always gets <c>role</c>; a standard client gets <see cref="Role"/> and <see cref="Roles"/> only
/// when it asked for the scope <c>roles</c> (then they are null here, else they are set).
/// </summary>
public sealed record IdTokenClaims(string Issuer, string ClientId, string Subject, string Sid, DateTimeOffset IssuedAt, DateTimeOffset AuthTime, string? Nonce, string? Name, string? Role, string Strength = "password", RoleSet? Roles = null, IReadOnlyDictionary<string, string>? Look = null);

/// <summary>What the signed access token of a standard client says (RFC 9068): <c>aud</c> is the client id, <c>jti</c> names the row that lets userinfo and a revocation reach it.</summary>
public sealed record AccessTokenClaims(string Issuer, string ClientId, string Subject, string Sid, DateTimeOffset IssuedAt, string Scope, string Jti, string? Role, RoleSet? Roles);

/// <summary>What a logout token says (OIDC Back-Channel Logout 1.0). <see cref="Sid"/> empty: every session of the person. <see cref="AccessEnded"/>: the person may no longer use the app (base claim <c>access_ended</c>).</summary>
public sealed record LogoutTokenClaims(string Issuer, string ClientId, string Subject, string Sid, DateTimeOffset IssuedAt, string Jti, bool AccessEnded = false);

/// <summary>The event that a person's settings changed (decision 165): the app, the person and every value they have set (what is missing is cleared at the app).</summary>
public sealed record SettingsTokenClaims(string Issuer, string ClientId, string Subject, DateTimeOffset IssuedAt, string Jti, IReadOnlyDictionary<string, string> Look);

/// <summary>
/// The hub\'s order to one linked app about its Google grant (decision 146, base CONTRACT.md "One return address for the hub's Google client", point 6): the app (<see cref="ClientId"/>, its sign-in client), the person as the app knows them
/// (<see cref="Subject"/>), when it was made, its one use and what is asked (<see cref="Action"/>: <c>status</c> or <c>revoke</c>).
/// </summary>
public sealed record GoogleGrantClaims(string Issuer, string ClientId, string Subject, DateTimeOffset IssuedAt, string Jti, string Action);

/// <summary>The order about a person's AI switches in one app (base decision 1064): both values null asks, else it sets.</summary>
public sealed record AiChoiceClaims(string Issuer, string ClientId, string Subject, DateTimeOffset IssuedAt, string Jti, bool? Enabled = null, bool? Tools = null);

/// <summary>
/// What a statement of the hub for ONE tool call says (the old docs/TOOL-STATEMENTS.md): the person (<see cref="Subject"/>, the sub the apps know them by), the app the call is for (<see cref="Audience"/>, its stored origin, never normalised), the caller that is allowed to ask
/// (<see cref="Azp"/>, the AI app's client id), the client it works for, the tool and the fingerprint of its arguments (<see cref="Args"/>, 43 characters), and how the call claims its right (<see cref="Mode"/>: <c>read</c>, <c>approved</c> or <c>freed</c>).
/// </summary>
public sealed record ToolStatementClaims(string Issuer, string Audience, string Subject, string Azp, string ClientId, string ClientName, string Tool, string Args, string Mode, string Jti, DateTimeOffset IssuedAt, string? Chat = null, string? ForApp = null, DateTimeOffset? ChatEnds = null, bool Card = false);

/// <summary>
/// Signed tokens with Microsoft's token library (<c>JsonWebTokenHandler</c>, CODE-02). The payload is written by hand as JSON (no reflection JSON), the library signs and checks. The algorithm is always ES256; a token with another
/// algorithm is never accepted (ES256 or RS256, by the key the client was given: <see cref="AlgOf"/>). The tool statements of the hub (<c>tool+jwt</c>) are signed with the same key (<see cref="CreateToolStatement"/>, step 3c); they are never taken for a hint.
/// </summary>
public static class IssuerTokens
{
    public const string Alg = SecurityAlgorithms.EcdsaSha256;
    public const string RsAlg = SecurityAlgorithms.RsaSha256;
    public const string LogoutType = "logout+jwt";

    /// <summary>The type of the settings event (header <c>typ</c>) and the name of its event; the base checks exactly these. Refused as an <c>id_token_hint</c>.</summary>
    public const string SettingsType = "settings+jwt", SettingsEvent = "urn:base:event:settings";
    public const string AccessType = "at+jwt";

    /// <summary>The type of the hub's order about its Google grant (header <c>typ</c>); the app checks exactly this value. Refused as an <c>id_token_hint</c>.</summary>
    public const string GoogleGrantType = "google-grant+jwt";

    public const string AiChoiceType = "ai-choice+jwt";

    /// <summary>So long the order about a Google grant holds (the app accepts at most two minutes between <c>iat</c> and <c>exp</c>).</summary>
    public static readonly TimeSpan GoogleGrantLifetime = TimeSpan.FromMinutes(2);

    /// <summary>The algorithms of a client's tokens: ES256 (every existing app) or RS256.</summary>
    public static bool AlgOk(string? alg) => alg is Alg or RsAlg;

    /// <summary>The algorithm a key signs with.</summary>
    public static string AlgOf(SecurityKey key) => key is RsaSecurityKey ? RsAlg : Alg;

    /// <summary>The type of the hub's statement for a tool call (header <c>typ</c>); the base checks exactly this value. Refused as an <c>id_token_hint</c>.</summary>
    public const string ToolType = "tool+jwt";

    /// <summary>So short a statement lives: it is made for one call and used at once. The base accepts at most 60 seconds between <c>iat</c> and <c>exp</c>.</summary>
    public static readonly TimeSpan ToolStatementLifetime = TimeSpan.FromSeconds(30);

    private static readonly JsonWebTokenHandler Handler = new() { MapInboundClaims = false };

    /// <summary>How a session began as the <c>amr</c> claim says it: a passkey is hardware key and user verification, anything else password and one-time code.</summary>
    public static string[] Amr(string? strength) => strength == "passkey" ? ["hwk", "user"] : ["pwd", "otp"];

    private static string Json(Action<Utf8JsonWriter> write)
    {
        using var ms = new MemoryStream();
        using (var w = new Utf8JsonWriter(ms)) { w.WriteStartObject(); write(w); w.WriteEndObject(); }
        return Encoding.UTF8.GetString(ms.ToArray());
    }

    public static string CreateIdToken(IdTokenClaims c, SecurityKey signingKey, TimeSpan lifetime)
    {
        var payload = Json(w =>
        {
            w.WriteString("iss", c.Issuer);
            w.WriteString("sub", c.Subject);
            w.WriteString("aud", c.ClientId);
            w.WriteNumber("exp", c.IssuedAt.Add(lifetime).ToUnixTimeSeconds());
            w.WriteNumber("iat", c.IssuedAt.ToUnixTimeSeconds());
            w.WriteNumber("auth_time", c.AuthTime.ToUnixTimeSeconds());
            if (c.Nonce is not null) w.WriteString("nonce", c.Nonce);
            w.WriteString("sid", c.Sid);
            w.WriteStartArray("amr"); foreach (var m in Amr(c.Strength)) w.WriteStringValue(m); w.WriteEndArray();
            if (c.Name is not null) { w.WriteString("name", c.Name); w.WriteString("preferred_username", c.Name); }
            WriteRoles(w, c.Role, c.Roles);
            if (c.Look is not null) PersonLook.Write(w, c.Look);
        });
        return Handler.CreateToken(payload, new SigningCredentials(signingKey, AlgOf(signingKey)));
    }

    /// <summary>The role claims of a token or of userinfo: <c>role</c> when there is one, and <c>entitlements</c> and <c>mat_quotas</c> when the scope <c>roles</c> asked for them.</summary>
    public static void WriteRoles(Utf8JsonWriter w, string? role, RoleSet? roles)
    {
        if (role is not null) w.WriteString("role", role);
        if (roles is null) return;
        w.WriteStartArray("entitlements"); foreach (var e in roles.Entitlements) w.WriteStringValue(e); w.WriteEndArray();
        w.WriteStartObject("mat_quotas");
        foreach (var (k, v) in roles.Quotas) { if (v is { } n) w.WriteNumber(k, n); else w.WriteNull(k); }
        w.WriteEndObject();
    }

    /// <summary>The signed access token of a standard client (type <c>at+jwt</c>, the client's algorithm): <c>iss</c>, <c>sub</c>, <c>aud</c> (the client id), <c>client_id</c>, <c>scope</c>, <c>exp</c>, <c>iat</c>, <c>jti</c>, <c>sid</c>, and the role claims with the scope <c>roles</c>.</summary>
    public static string CreateAccessToken(AccessTokenClaims c, SecurityKey signingKey, TimeSpan lifetime)
    {
        var payload = Json(w =>
        {
            w.WriteString("iss", c.Issuer);
            w.WriteString("sub", c.Subject);
            w.WriteString("aud", c.ClientId);
            w.WriteString("client_id", c.ClientId);
            w.WriteString("scope", c.Scope);
            w.WriteNumber("exp", c.IssuedAt.Add(lifetime).ToUnixTimeSeconds());
            w.WriteNumber("iat", c.IssuedAt.ToUnixTimeSeconds());
            w.WriteString("jti", c.Jti);
            w.WriteString("sid", c.Sid);
            WriteRoles(w, c.Role, c.Roles);
        });
        return Handler.CreateToken(payload, new SigningCredentials(signingKey, AlgOf(signingKey)), new Dictionary<string, object> { ["typ"] = AccessType });
    }

    /// <summary>The logout token: type logout+jwt, iss, aud, iat, exp, jti, events, sid (when it names a session) and sub, access_ended (only when the access ended), no nonce (OIDC Back-Channel Logout 1.0, section 2.4).</summary>
    public static string CreateLogoutToken(LogoutTokenClaims c, SecurityKey signingKey)
    {
        var payload = Json(w =>
        {
            w.WriteString("iss", c.Issuer);
            w.WriteString("aud", c.ClientId);
            w.WriteNumber("iat", c.IssuedAt.ToUnixTimeSeconds());
            w.WriteNumber("exp", c.IssuedAt.Add(IssuerRules.LogoutTokenLifetime).ToUnixTimeSeconds());
            w.WriteString("jti", c.Jti);
            w.WriteStartObject("events"); w.WriteStartObject(IssuerRules.BackchannelEvent); w.WriteEndObject(); w.WriteEndObject();
            if (c.Sid.Length > 0) w.WriteString("sid", c.Sid);
            w.WriteString("sub", c.Subject);
            if (c.AccessEnded) w.WriteBoolean("access_ended", true);          // never false: an ordinary sign-out says nothing about access
        });
        return Handler.CreateToken(payload, new SigningCredentials(signingKey, AlgOf(signingKey)), new Dictionary<string, object> { ["typ"] = LogoutType });
    }

    /// <summary>The settings event: type settings+jwt, iss, aud, iat, exp, jti, events, sub and the values, no nonce; the key, the algorithm and the life of the app\'s logout token.</summary>
    public static string CreateSettingsToken(SettingsTokenClaims c, SecurityKey signingKey)
    {
        var payload = Json(w =>
        {
            w.WriteString("iss", c.Issuer);
            w.WriteString("aud", c.ClientId);
            w.WriteNumber("iat", c.IssuedAt.ToUnixTimeSeconds());
            w.WriteNumber("exp", c.IssuedAt.Add(IssuerRules.LogoutTokenLifetime).ToUnixTimeSeconds());
            w.WriteString("jti", c.Jti);
            w.WriteStartObject("events"); w.WriteStartObject(SettingsEvent); w.WriteEndObject(); w.WriteEndObject();
            w.WriteString("sub", c.Subject);
            PersonLook.Write(w, c.Look);
        });
        return Handler.CreateToken(payload, new SigningCredentials(signingKey, AlgOf(signingKey)), new Dictionary<string, object> { ["typ"] = SettingsType });
    }

    /// <summary>
    /// The order about a Google grant (header <c>typ</c> <c>google-grant+jwt</c>, the key and algorithm of the app's logout token): <c>iss</c>, <c>aud</c>, <c>sub</c>, <c>iat</c>, <c>exp</c> (two minutes), <c>jti</c> and <c>action</c>, and nothing else.
    /// </summary>
    public static string CreateGoogleGrant(GoogleGrantClaims c, SecurityKey signingKey)
    {
        var payload = Json(w =>
        {
            w.WriteString("iss", c.Issuer);
            w.WriteString("aud", c.ClientId);
            w.WriteString("sub", c.Subject);
            w.WriteNumber("iat", c.IssuedAt.ToUnixTimeSeconds());
            w.WriteNumber("exp", c.IssuedAt.ToUnixTimeSeconds() + (long)GoogleGrantLifetime.TotalSeconds);
            w.WriteString("jti", c.Jti);
            w.WriteString("action", c.Action);
        });
        return Handler.CreateToken(payload, new SigningCredentials(signingKey, AlgOf(signingKey)), new Dictionary<string, object> { ["typ"] = GoogleGrantType });
    }

    /// <summary>
    /// The order about a person's two AI switches (header <c>typ</c> <c>ai-choice+jwt</c>, base decision 1064), signed like the Google order: exactly <c>iss</c>, <c>aud</c>, <c>sub</c>, <c>iat</c>, <c>exp</c> (two minutes), <c>jti</c>, <c>action</c>
    /// (<c>status</c>, or <c>set</c> with one or both of <c>enabled</c> and <c>tools</c> as booleans) and nothing else.
    /// </summary>
    public static string CreateAiChoice(AiChoiceClaims c, SecurityKey signingKey)
    {
        var payload = Json(w =>
        {
            w.WriteString("iss", c.Issuer);
            w.WriteString("aud", c.ClientId);
            w.WriteString("sub", c.Subject);
            w.WriteNumber("iat", c.IssuedAt.ToUnixTimeSeconds());
            w.WriteNumber("exp", c.IssuedAt.ToUnixTimeSeconds() + (long)GoogleGrantLifetime.TotalSeconds);
            w.WriteString("jti", c.Jti);
            w.WriteString("action", c.Enabled is null && c.Tools is null ? "status" : "set");
            if (c.Enabled is { } on) w.WriteBoolean("enabled", on);
            if (c.Tools is { } may) w.WriteBoolean("tools", may);
        });
        return Handler.CreateToken(payload, new SigningCredentials(signingKey, AlgOf(signingKey)), new Dictionary<string, object> { ["typ"] = AiChoiceType });
    }

    /// <summary>
    /// The statement of the hub for a tool call (header <c>typ</c> <c>tool+jwt</c>, ES256, the same key as the ID tokens): <c>iss</c>, <c>aud</c>, <c>sub</c>, <c>azp</c>, <c>cli</c> {id, name}, <c>tool</c>, <c>args</c>, <c>mode</c>, <c>jti</c>, <c>iat</c>, <c>exp</c> (30 seconds), and <c>via</c> <c>card</c> only for a yes from a suggestion card. No nonce, no sid, no events: it is neither an ID token nor a logout token, and <see cref="ReadHintAsync"/> refuses it.
    /// </summary>
    public static string CreateToolStatement(ToolStatementClaims c, SecurityKey signingKey)
    {
        var payload = Json(w =>
        {
            w.WriteString("iss", c.Issuer);
            w.WriteString("aud", c.Audience);
            w.WriteString("sub", c.Subject);
            w.WriteString("azp", c.Azp);
            w.WriteStartObject("cli"); w.WriteString("id", c.ClientId); w.WriteString("name", c.ClientName); w.WriteEndObject();
            w.WriteString("tool", c.Tool);
            w.WriteString("args", c.Args);
            w.WriteString("mode", c.Mode);
            // via "card" (base decision 612): the yes was a press on a suggestion card in the AI app; only with approved, and the base refuses it for a dangerous tool
            if (c.Card) w.WriteString("via", "card");
            // the mode chat (base decision 394): the chat, the app the person's yes is for and its end; no fingerprint of values and no stp
            if (c.Chat is not null) { w.WriteString("chat", c.Chat); w.WriteString("app", c.ForApp!); w.WriteNumber("cex", c.ChatEnds!.Value.ToUnixTimeSeconds()); }
            w.WriteString("jti", c.Jti);
            w.WriteNumber("iat", c.IssuedAt.ToUnixTimeSeconds());
            w.WriteNumber("exp", c.IssuedAt.Add(ToolStatementLifetime).ToUnixTimeSeconds());
        });
        return Handler.CreateToken(payload, new SigningCredentials(signingKey, Alg), new Dictionary<string, object> { ["typ"] = ToolType });
    }

    /// <summary>
    /// Checks an ID token issued by JulOS as the hint for signing out (<c>id_token_hint</c>): signature with one of our keys, issuer, ES256 or RS256 only. The lifetime is not checked (a hint may be expired, OIDC RP-Initiated Logout 1.0).
    /// Gives the token or null.
    /// </summary>
    public static async Task<JsonWebToken?> ReadHintAsync(string? token, string issuer, IEnumerable<SecurityKey> keys)
    {
        if (string.IsNullOrEmpty(token) || token.Length > 4096) return null;
        var parameters = new TokenValidationParameters
        {
            ValidIssuer = issuer, ValidateIssuer = true, ValidateAudience = false, ValidateLifetime = false,
            IssuerSigningKeys = keys, ValidateIssuerSigningKey = true, RequireSignedTokens = true, ValidAlgorithms = [Alg, RsAlg],
        };
        var result = await Handler.ValidateTokenAsync(token, parameters);
        if (!result.IsValid || result.SecurityToken is not JsonWebToken jwt) return null;
        // a logout token (signed by us, but sent to the app and kept in its logs) is neither an ID token nor a hint; neither is a statement for a tool call (tool+jwt, signed with the same key and sent to the app): otherwise
        // it could be used to start the sign-out of a person
        if (string.Equals(jwt.Typ, LogoutType, StringComparison.OrdinalIgnoreCase) || string.Equals(jwt.Typ, ToolType, StringComparison.OrdinalIgnoreCase) || string.Equals(jwt.Typ, AccessType, StringComparison.OrdinalIgnoreCase)
            || string.Equals(jwt.Typ, GoogleGrantType, StringComparison.OrdinalIgnoreCase) || string.Equals(jwt.Typ, SettingsType, StringComparison.OrdinalIgnoreCase) || jwt.TryGetPayloadValue<object>("events", out _) || jwt.TryGetPayloadValue<object>("cli", out _)) return null;
        return jwt;
    }

    /// <summary>
    /// Checks the signed access token of a standard client when it comes back (at userinfo): signature with one of our keys, issuer, lifetime, ES256 or RS256, and the type <c>at+jwt</c> (an ID token, a logout token or a statement is not an access token). Gives the token or null.
    /// </summary>
    public static async Task<JsonWebToken?> ReadAccessTokenAsync(string? token, string issuer, IEnumerable<SecurityKey> keys)
    {
        if (string.IsNullOrEmpty(token) || token.Length > 4096) return null;
        var parameters = new TokenValidationParameters
        {
            ValidIssuer = issuer, ValidateIssuer = true, ValidateAudience = false, ValidateLifetime = true, ClockSkew = TimeSpan.FromSeconds(5),
            IssuerSigningKeys = keys, ValidateIssuerSigningKey = true, RequireSignedTokens = true, ValidAlgorithms = [Alg, RsAlg],
        };
        var result = await Handler.ValidateTokenAsync(token, parameters);
        if (!result.IsValid || result.SecurityToken is not JsonWebToken jwt) return null;
        return string.Equals(jwt.Typ, AccessType, StringComparison.OrdinalIgnoreCase) ? jwt : null;
    }

    /// <summary>A claim as text (or null).</summary>
    public static string? Claim(JsonWebToken t, string name) => t.TryGetPayloadValue<string>(name, out var v) ? v : null;

    /// <summary>The audience of a token (with us always exactly the client_id).</summary>
    public static string? Audience(JsonWebToken t) => t.Audiences.FirstOrDefault();
}

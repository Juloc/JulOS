using System.Text;
using System.Text.Json;
using Microsoft.IdentityModel.JsonWebTokens;
using Microsoft.IdentityModel.Tokens;

namespace JulOS.Hub;

/// <summary>What an ID token says (the claims the connected apps read: <c>sub</c> is the id the apps know the person by, <c>role</c> the person's role in that app).</summary>
public sealed record IdTokenClaims(string Issuer, string ClientId, string Subject, string Sid, DateTimeOffset IssuedAt, DateTimeOffset AuthTime, string? Nonce, string? Name, string Role, string Strength = "password");

/// <summary>What a logout token says (OIDC Back-Channel Logout 1.0).</summary>
public sealed record LogoutTokenClaims(string Issuer, string ClientId, string Subject, string Sid, DateTimeOffset IssuedAt, string Jti);

/// <summary>
/// Signed tokens with Microsoft's token library (<c>JsonWebTokenHandler</c>, CODE-02). The payload is written by hand as JSON (no reflection JSON), the library signs and checks. The algorithm is always ES256; a token with another
/// algorithm is never accepted. The tool statements of the hub (<c>tool+jwt</c>) are signed with the same key but belong to step 4 (docs/ON-BASE.md); here only their type is known, so one can never be taken for a hint.
/// </summary>
public static class IssuerTokens
{
    public const string Alg = SecurityAlgorithms.EcdsaSha256;
    public const string LogoutType = "logout+jwt";

    /// <summary>The type of the hub's statement for a tool call (header <c>typ</c>); the base checks exactly this value. Refused as an <c>id_token_hint</c>.</summary>
    public const string ToolType = "tool+jwt";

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
            w.WriteString("role", c.Role);
        });
        return Handler.CreateToken(payload, new SigningCredentials(signingKey, Alg));
    }

    /// <summary>The logout token: type logout+jwt, iss, aud, iat, exp, jti, events, sid and sub, no nonce (OIDC Back-Channel Logout 1.0, section 2.4).</summary>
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
            w.WriteString("sid", c.Sid);
            w.WriteString("sub", c.Subject);
        });
        return Handler.CreateToken(payload, new SigningCredentials(signingKey, Alg), new Dictionary<string, object> { ["typ"] = LogoutType });
    }

    /// <summary>
    /// Checks an ID token issued by JulOS as the hint for signing out (<c>id_token_hint</c>): signature with one of our keys, issuer, ES256 only. The lifetime is not checked (a hint may be expired, OIDC RP-Initiated Logout 1.0).
    /// Gives the token or null.
    /// </summary>
    public static async Task<JsonWebToken?> ReadHintAsync(string? token, string issuer, IEnumerable<SecurityKey> keys)
    {
        if (string.IsNullOrEmpty(token) || token.Length > 4096) return null;
        var parameters = new TokenValidationParameters
        {
            ValidIssuer = issuer, ValidateIssuer = true, ValidateAudience = false, ValidateLifetime = false,
            IssuerSigningKeys = keys, ValidateIssuerSigningKey = true, RequireSignedTokens = true, ValidAlgorithms = [Alg],
        };
        var result = await Handler.ValidateTokenAsync(token, parameters);
        if (!result.IsValid || result.SecurityToken is not JsonWebToken jwt) return null;
        // a logout token (signed by us, but sent to the app and kept in its logs) is neither an ID token nor a hint; neither is a statement for a tool call (tool+jwt, signed with the same key and sent to the app): otherwise
        // it could be used to start the sign-out of a person
        if (string.Equals(jwt.Typ, LogoutType, StringComparison.OrdinalIgnoreCase) || string.Equals(jwt.Typ, ToolType, StringComparison.OrdinalIgnoreCase)
            || jwt.TryGetPayloadValue<object>("events", out _) || jwt.TryGetPayloadValue<object>("cli", out _)) return null;
        return jwt;
    }

    /// <summary>A claim as text (or null).</summary>
    public static string? Claim(JsonWebToken t, string name) => t.TryGetPayloadValue<string>(name, out var v) ? v : null;

    /// <summary>The audience of a token (with us always exactly the client_id).</summary>
    public static string? Audience(JsonWebToken t) => t.Audiences.FirstOrDefault();
}

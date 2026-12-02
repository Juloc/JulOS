using System.Text;
using System.Text.Json;
using Microsoft.IdentityModel.JsonWebTokens;
using Microsoft.IdentityModel.Tokens;

namespace JulOS.Backend.Logic;

/// <summary>Was ein ID-Token sagt (docs/SIGN-IN.md, Ansprueche).</summary>
public sealed record IdTokenClaims(string Issuer, string ClientId, string Subject, string Sid, DateTimeOffset IssuedAt, DateTimeOffset AuthTime, string? Nonce, string? Name, string Role, string Strength = "password");

/// <summary>Was ein Logout-Token sagt (OIDC Back-Channel Logout 1.0).</summary>
public sealed record LogoutTokenClaims(string Issuer, string ClientId, string Subject, string Sid, DateTimeOffset IssuedAt, string Jti);

/// <summary>
/// Was eine Aussage des Hubs fuer einen Werkzeugaufruf sagt (docs/TOOL-STATEMENTS.md): fuer genau diesen einen Aufruf einer App, 30 Sekunden gueltig. <paramref name="Mode"/> ist read, approved oder freed; <paramref name="Stp"/>: die Freigabe
/// kam mit einem frischen zweiten Faktor (nur bei approved moeglich); <paramref name="Args"/> ist der Fingerabdruck der Argumente (<see cref="ToolArgs"/>).
/// </summary>
public sealed record ToolStatementClaims(string Issuer, string Audience, string Subject, string Azp, string ClientId, string ClientName, string Tool, string Args, string Mode, bool Stp, string Jti, DateTimeOffset IssuedAt);

/// <summary>
/// Signierte Token mit Microsofts Token-Bibliothek (JsonWebTokenHandler). Die Nutzlast wird hier von Hand als JSON geschrieben (kein Reflection-JSON: der Server laeuft ohne),
/// signiert und geprueft wird von der Bibliothek. Algorithmus ist immer ES256; ein Token mit einem anderen Algorithmus wird nie angenommen.
/// </summary>
public static class OidcTokens
{
    public const string Alg = SecurityAlgorithms.EcdsaSha256;
    public const string LogoutType = "logout+jwt";
    /// <summary>Der Typ der Aussage fuer einen Werkzeugaufruf (Kopfzeile typ); base prueft genau diesen Wert.</summary>
    public const string ToolType = "tool+jwt";
    /// <summary>So kurz gilt eine Aussage: sie wird fuer einen Aufruf gebraucht und gleich benutzt.</summary>
    public static readonly TimeSpan ToolStatementLifetime = TimeSpan.FromSeconds(30);

    private static readonly JsonWebTokenHandler Handler = new() { MapInboundClaims = false };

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
            w.WriteStartArray("amr"); foreach (var m in PasskeyRules.Amr(c.Strength)) w.WriteStringValue(m); w.WriteEndArray();
            if (c.Name is not null) { w.WriteString("name", c.Name); w.WriteString("preferred_username", c.Name); }
            w.WriteString("role", c.Role);
        });
        return Handler.CreateToken(payload, new SigningCredentials(signingKey, Alg));
    }

    /// <summary>Das Logout-Token: Typ logout+jwt, iss, aud, iat, exp, jti, events, sid und sub, kein nonce (OIDC Back-Channel Logout 1.0, Abschnitt 2.4).</summary>
    public static string CreateLogoutToken(LogoutTokenClaims c, SecurityKey signingKey)
    {
        var payload = Json(w =>
        {
            w.WriteString("iss", c.Issuer);
            w.WriteString("aud", c.ClientId);
            w.WriteNumber("iat", c.IssuedAt.ToUnixTimeSeconds());
            w.WriteNumber("exp", c.IssuedAt.Add(OidcRules.LogoutTokenLifetime).ToUnixTimeSeconds());
            w.WriteString("jti", c.Jti);
            w.WriteStartObject("events"); w.WriteStartObject(OidcRules.BackchannelEvent); w.WriteEndObject(); w.WriteEndObject();
            w.WriteString("sid", c.Sid);
            w.WriteString("sub", c.Subject);
        });
        return Handler.CreateToken(payload, new SigningCredentials(signingKey, Alg), new Dictionary<string, object> { ["typ"] = LogoutType });
    }

    /// <summary>
    /// Die Aussage des Hubs fuer einen Werkzeugaufruf (typ tool+jwt, ES256, derselbe Schluessel wie die ID-Token): iss, aud (die gespeicherte Adresse der App), sub, azp, cli {id, name}, tool, args, mode, jti, iat, exp (30 Sekunden); stp nur, wenn wahr.
    /// Kein nonce, kein sid, kein events: sie ist weder ID-Token noch Logout-Token, und <see cref="ReadHintAsync"/> lehnt sie ab.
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
            if (c.Stp) w.WriteBoolean("stp", true);
            w.WriteString("jti", c.Jti);
            w.WriteNumber("iat", c.IssuedAt.ToUnixTimeSeconds());
            w.WriteNumber("exp", c.IssuedAt.Add(ToolStatementLifetime).ToUnixTimeSeconds());
        });
        return Handler.CreateToken(payload, new SigningCredentials(signingKey, Alg), new Dictionary<string, object> { ["typ"] = ToolType });
    }

    /// <summary>
    /// Prueft ein von JulOS ausgestelltes ID-Token als Hinweis fuer das Abmelden (id_token_hint): Signatur mit einem unserer Schluessel, Aussteller, nur ES256.
    /// Die Laufzeit wird nicht geprueft (ein Hinweis darf abgelaufen sein, OIDC RP-Initiated Logout 1.0). Gibt das Token oder null.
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
        // ein Logout-Token (von uns signiert, aber an die App geschickt und dort in Protokollen) ist kein ID-Token und kein Hinweis; eine Aussage fuer einen Werkzeugaufruf (tool+jwt, mit demselben Schluessel signiert
        // und an die App geschickt) ebenso nicht: sonst liesse sich mit ihr das Abmelden einer Person anstossen
        if (string.Equals(jwt.Typ, LogoutType, StringComparison.OrdinalIgnoreCase) || string.Equals(jwt.Typ, ToolType, StringComparison.OrdinalIgnoreCase)
            || jwt.TryGetPayloadValue<object>("events", out _) || jwt.TryGetPayloadValue<object>("cli", out _)) return null;
        return jwt;
    }

    /// <summary>Ein Anspruch als Text (oder null).</summary>
    public static string? Claim(JsonWebToken t, string name) => t.TryGetPayloadValue<string>(name, out var v) ? v : null;

    /// <summary>Der Zielgruppen-Eintrag eines Tokens (bei uns immer genau die client_id).</summary>
    public static string? Audience(JsonWebToken t) => t.Audiences.FirstOrDefault();
}

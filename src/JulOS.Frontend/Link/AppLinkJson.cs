using System.Text.Json.Serialization;

namespace JulOS.Frontend.Link;

// Eine App verbinden (docs/SCOPE-HUB.md Teil e). Die Namen der Anfrage folgen dem Austausch nach OAuth (snake_case); die Antwort ist camelCase wie die uebrige API.
internal sealed record LinkTokenRequest(string? Code, [property: JsonPropertyName("code_verifier")] string? CodeVerifier, string? Return);
internal sealed record LinkAiAccess(string Base, string Key);
internal sealed record LinkOidcAccess(string Issuer, string ClientId, string ClientSecret);
internal sealed record LinkTokenResponse(Guid AppId, string[] Scopes, LinkAiAccess? Ai, LinkOidcAccess? Oidc);
internal sealed record LinkErrorBody(string Error, [property: JsonPropertyName("error_description")] string? ErrorDescription = null);

/// <summary>Die Antwort der Seite auf Verbinden oder Abbrechen: wohin der Browser jetzt geht (zur App zurueck), oder ein Fehler.</summary>
internal sealed record LinkConfirmRequest(
    string? Action, [property: JsonPropertyName("form_token")] string? FormToken, string? Name, string? Return, string? State,
    [property: JsonPropertyName("code_challenge")] string? CodeChallenge, [property: JsonPropertyName("oidc_redirect")] string? OidcRedirect,
    [property: JsonPropertyName("oidc_post_logout")] string? OidcPostLogout, [property: JsonPropertyName("oidc_backchannel_logout")] string? OidcBackchannelLogout,
    [property: JsonPropertyName("oidc_roles")] string? OidcRoles, bool? Ai, bool? SignIn, bool? Private, long? Daily, long? Monthly);
internal sealed record LinkConfirmResponse(string Location);
internal sealed record LinkMessage(string Error);

/// <summary>Das, was zwischen Verbinden und Austausch verschluesselt in der Datenbank liegt (nur bis zum Einloesen des Codes).</summary>
internal sealed record LinkPayload(Guid AppId, string[] Scopes, string? AiKey, string? OidcIssuer, string? OidcClientId, string? OidcClientSecret);

/// <summary>JSON ohne Reflection fuer das Verbinden (eigener Kontext). Felder ohne Wert stehen als null in der Antwort des Austauschs: die App unterscheidet "nicht verbunden" von "nicht geliefert".</summary>
[JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase, DefaultIgnoreCondition = JsonIgnoreCondition.Never)]
[JsonSerializable(typeof(LinkTokenRequest))]
[JsonSerializable(typeof(LinkTokenResponse))]
[JsonSerializable(typeof(LinkErrorBody))]
[JsonSerializable(typeof(LinkConfirmRequest))]
[JsonSerializable(typeof(LinkConfirmResponse))]
[JsonSerializable(typeof(LinkMessage))]
[JsonSerializable(typeof(LinkPayload))]
internal sealed partial class LinkJson : JsonSerializerContext;

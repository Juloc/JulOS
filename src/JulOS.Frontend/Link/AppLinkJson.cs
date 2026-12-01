using System.Text.Json.Serialization;

namespace JulOS.Frontend.Link;

// Eine App verbinden (docs/SCOPE-HUB.md Teil e, ein gemeinsames "connect" fuer die Familie). Die Namen der Anfrage folgen dem Austausch nach OAuth (snake_case); die Antwort ist camelCase wie die uebrige API.
internal sealed record LinkTokenRequest(string? Code, [property: JsonPropertyName("code_verifier")] string? CodeVerifier, string? Return);
internal sealed record LinkSignin(string Issuer, string ClientId, string ClientSecret);
/// <summary>Key: der Schluessel der App (immer). Base: die oeffentliche Adresse von JulOS (nur der Ursprung; die Wege haengt der Client selbst an).</summary>
internal sealed record LinkTokenResponse(Guid AppId, string[] Scopes, string Key, string Base, LinkSignin? Signin);

/// <summary>Die Anfrage der Seite auf Verbinden oder Abbrechen (die versteckten Felder der Seite und was angehakt ist).</summary>
internal sealed record LinkConfirmRequest(
    string? Action, [property: JsonPropertyName("form_token")] string? FormToken, string? App, string? Return, string? Want, string? State,
    [property: JsonPropertyName("code_challenge")] string? CodeChallenge, [property: JsonPropertyName("code_challenge_method")] string? CodeChallengeMethod,
    [property: JsonPropertyName("signin_redirect")] string? SigninRedirect, [property: JsonPropertyName("signin_post_logout")] string? SigninPostLogout,
    [property: JsonPropertyName("signin_backchannel_logout")] string? SigninBackchannelLogout, [property: JsonPropertyName("signin_roles")] string? SigninRoles,
    bool? Ai, bool? SignIn, bool? Private, bool? ReplaceReturn, long? Daily, long? Monthly);
internal sealed record LinkConfirmResponse(string Location);
internal sealed record LinkMessage(string Error);

/// <summary>Das, was zwischen Verbinden und Austausch verschluesselt in der Datenbank liegt (nur bis zum Einloesen des Codes).</summary>
internal sealed record LinkPayload(Guid AppId, string[] Scopes, string? AiKey, string? Issuer, string? ClientId, string? ClientSecret);

/// <summary>JSON ohne Reflection fuer das Verbinden (eigener Kontext). Felder ohne Wert stehen als null in der Antwort des Austauschs: die App unterscheidet "nicht verbunden" von "nicht geliefert".</summary>
[JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase, DefaultIgnoreCondition = JsonIgnoreCondition.Never)]
[JsonSerializable(typeof(LinkTokenRequest))]
[JsonSerializable(typeof(LinkTokenResponse))]
[JsonSerializable(typeof(LinkConfirmRequest))]
[JsonSerializable(typeof(LinkConfirmResponse))]
[JsonSerializable(typeof(LinkMessage))]
[JsonSerializable(typeof(LinkPayload))]
internal sealed partial class LinkJson : JsonSerializerContext;

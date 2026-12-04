using System.Text.Json;
using System.Text.Json.Serialization;
using JulOS.Frontend.Link;

namespace JulOS.Frontend.Link;

// Eine App verbinden (docs/SCOPE-HUB.md Teil e, ein gemeinsames "connect" fuer die Familie). Die Namen der Anfrage folgen dem Austausch nach OAuth (snake_case); die Antwort ist camelCase wie die uebrige API.
internal sealed record LinkTokenRequest(string? Code, [property: JsonPropertyName("code_verifier")] string? CodeVerifier, string? Return, JsonElement? KeyKeep = null, string? Grant = null, string? Origin = null);
internal sealed record LinkSignin(string Issuer, string ClientId, string ClientSecret);
/// <summary>Key: der Schluessel der App (immer). Base: die oeffentliche Adresse von JulOS (nur der Ursprung; die Wege haengt der Client selbst an).</summary>
/// <summary>Ai: die KI laeuft ueber die KI-App; Base ist deren oeffentliche Adresse, Key der Schluessel der App dort (sonst null: die KI laeuft ueber JulOS selbst).</summary>
/// Key fehlt, wenn der Schluessel dort behalten wurde (dann keyKept: true); nur Hashes liegen vor, ein alter Schluessel wird nie noch einmal geschickt (CONTRACT-03).
internal sealed record LinkAi(string Base, [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? Key = null, [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] bool? KeyKept = null);
internal sealed record LinkTokenResponse(Guid AppId, string[] Scopes, [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? Key, string Base, LinkSignin? Signin, LinkAi? Ai = null, [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] bool? KeyKept = null);

/// <summary>Die Anfrage der Seite auf Verbinden oder Abbrechen (die versteckten Felder der Seite und was angehakt ist).</summary>
internal sealed record LinkConfirmRequest(
    string? Action, [property: JsonPropertyName("form_token")] string? FormToken, string? App, string? Return, string? Want, string? State,
    [property: JsonPropertyName("code_challenge")] string? CodeChallenge, [property: JsonPropertyName("code_challenge_method")] string? CodeChallengeMethod,
    [property: JsonPropertyName("signin_redirect")] string? SigninRedirect, [property: JsonPropertyName("signin_post_logout")] string? SigninPostLogout,
    [property: JsonPropertyName("signin_backchannel_logout")] string? SigninBackchannelLogout, [property: JsonPropertyName("signin_roles")] string? SigninRoles,
    bool? Ai, bool? SignIn, bool? Private, bool? ReplaceReturn, long? Daily, long? Monthly, bool? Tools = null, bool? Notify = null, bool? NewKey = null);
internal sealed record LinkConfirmResponse(string Location);
internal sealed record LinkMessage(string Error, [property: JsonPropertyName("form_token")] string? FormToken = null);

/// <summary>Das, was zwischen Verbinden und Austausch verschluesselt in der Datenbank liegt (nur bis zum Einloesen des Codes).</summary>
internal sealed record LinkPayload(Guid AppId, string[] Scopes, string? AiKey, string? Issuer, string? ClientId, string? ClientSecret, string? RemoteAiBase = null, string? RemoteAiKey = null, bool KeyKept = false, bool RemoteKept = false, long? Daily = null, long? Monthly = null);

// Einstellungen: JulOS mit der KI-App verbinden (A4)
internal sealed record AiLinkStateDto(bool Linked, string? Base, string? Inner, bool Private, DateTimeOffset? LinkedAt, int Pending = 0);
internal sealed record AiLinkStartRequest(string? Url, string? Inner, bool? Private);
internal sealed record AiLinkStartResponse(string Location);

/// <summary>JSON ohne Reflection fuer das Verbinden (eigener Kontext). Felder ohne Wert stehen als null in der Antwort des Austauschs: die App unterscheidet "nicht verbunden" von "nicht geliefert".</summary>
[JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase, DefaultIgnoreCondition = JsonIgnoreCondition.Never)]
[JsonSerializable(typeof(LinkTokenRequest))]
[JsonSerializable(typeof(LinkTokenResponse))]
[JsonSerializable(typeof(LinkConfirmRequest))]
[JsonSerializable(typeof(LinkConfirmResponse))]
[JsonSerializable(typeof(LinkMessage))]
[JsonSerializable(typeof(LinkPayload))]
[JsonSerializable(typeof(LinkAi))]
[JsonSerializable(typeof(AiLinkStateDto))]
[JsonSerializable(typeof(AiLinkStartRequest))]
[JsonSerializable(typeof(AiLinkStartResponse))]
internal sealed partial class LinkJson : JsonSerializerContext;

/// <summary>JSON der Aufrufe an die KI-App (A4): Namen wie dort (camelCase, Code und Verifier snake_case).</summary>
internal sealed record LinkTokenRequestOut(string Code, [property: JsonPropertyName("code_verifier")] string CodeVerifier, string Return);
internal sealed record SystemAppOut(string Name, string[] Allowed, long? DailyTokens, long? MonthlyTokens, int RatePerMinute, bool AllowFiles, string[] Scopes);

[JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase, DefaultIgnoreCondition = JsonIgnoreCondition.Never)]
[JsonSerializable(typeof(AiLinkConfig))]
[JsonSerializable(typeof(LinkTokenRequestOut))]
[JsonSerializable(typeof(SystemAppOut))]
internal sealed partial class AiLinkJson : JsonSerializerContext;

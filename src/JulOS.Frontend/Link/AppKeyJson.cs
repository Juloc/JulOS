using System.Text.Json.Serialization;
using JulOS.Frontend.Auth;

namespace JulOS.Frontend.Link;

// Fehler der Tore ohne Cookie: {error:{code,message,scope?}}
internal sealed record AiErrorDto(string Code, string Message, string? Scope = null);
internal sealed record AiErrorBody(AiErrorDto Error);

// Die Schluessel der verbundenen Apps in den Einstellungen (/api/ai/apps, hinter Sitzung)
internal sealed record AppKeyDto(Guid Id, string Name, string KeyHint, bool Active, string[] Scopes, DateTimeOffset CreatedAt, DateTimeOffset? LastUsedAt, string? Origin, bool InAiApp);
internal sealed record AppKeyListDto(AppKeyDto[] Apps);
internal sealed record AppScopesRequest(string[]? Scopes, bool? Install = null);
internal sealed record EnabledRequest(bool? Enabled);
internal sealed record ActiveRequest(bool? Active);

/// <summary>JSON ohne Reflection fuer die Schluessel der verbundenen Apps (eigener Kontext, damit AppJson unberuehrt bleibt).</summary>
[JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase, DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull)]
[JsonSerializable(typeof(AiErrorBody))]
[JsonSerializable(typeof(AppKeyListDto))]
[JsonSerializable(typeof(AppScopesRequest))]
[JsonSerializable(typeof(EnabledRequest))]
[JsonSerializable(typeof(ActiveRequest))]
[JsonSerializable(typeof(ErrorBody))]
internal sealed partial class AppKeyJson : JsonSerializerContext;

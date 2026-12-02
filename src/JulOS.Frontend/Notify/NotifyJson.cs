using System.Text.Json.Serialization;

namespace JulOS.Frontend.Notify;

internal sealed record NotifyAudience(string? Person, string? Role);
internal sealed record NotifyRequest(string? Kind, string? Title, string? Body, string? Href, NotifyAudience? Audience, string? Dedupe);
/// <summary>delivered: hub (gesendet ueber JulOS), app (die Person hat "von der App selbst" gewaehlt: die App sendet selbst), quiet (Ruhezeit), limit, none (kein Geraet), failed.</summary>
internal sealed record NotifyResult(string Person, string Delivered);
internal sealed record NotifyResponse(NotifyResult[] Results, string? Dropped);
internal sealed record NotifyError(string Code, string Message);
internal sealed record NotifyErrorBody(NotifyError Error);

// ---- Einstellungen der Person (hinter Sitzung) ----
internal sealed record NotifyAppDto(Guid Id, string Name, string Origin, string Choice);
internal sealed record NotifyAppsDto(NotifyAppDto[] Apps);
internal sealed record NotifyChoiceRequest(string? Choice);

[JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase, DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull)]
[JsonSerializable(typeof(NotifyRequest))]
[JsonSerializable(typeof(NotifyResponse))]
[JsonSerializable(typeof(NotifyErrorBody))]
[JsonSerializable(typeof(NotifyAppsDto))]
[JsonSerializable(typeof(NotifyChoiceRequest))]
internal sealed partial class NotifyJson : JsonSerializerContext;

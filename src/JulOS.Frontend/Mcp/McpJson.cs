using System.Text.Json.Serialization;
using JulOS.Frontend.Ai;
using JulOS.Frontend.Auth;
using JulOS.Frontend.Hosts;

namespace JulOS.Frontend.Mcp;

// ---- Verwaltung in den Einstellungen (/api/mcp, hinter Sitzung) ----
internal sealed record McpHostRef(Guid Host, string? Level, bool? LogsFree = null);
internal sealed record McpClientRequest(string? Name, DateTimeOffset? ExpiresAt, McpHostRef[]? Hosts);
internal sealed record McpClientHostDto(Guid Host, string Name, string Level, bool LogsFree);
internal sealed record McpClientDto(Guid Id, string Name, string KeyHint, bool Active, DateTimeOffset? ExpiresAt, bool Expired, DateTimeOffset CreatedAt, DateTimeOffset? LastUsedAt, McpClientHostDto[] Hosts);
internal sealed record McpHostOption(Guid Id, string Name);
internal sealed record McpStateDto(bool Enabled, int RatePerMinute, McpClientDto[] Clients, McpHostOption[] Hosts);
internal sealed record McpCreatedDto(McpClientDto Client, string Key);
internal sealed record McpKeyDto(string Key);
internal sealed record McpCallDto(DateTimeOffset At, string Client, string Tool, string? Host, string Result);
internal sealed record McpCallsDto(McpCallDto[] Calls);

// ---- Vorschlaege in den Einstellungen (/api/mcp/proposals, hinter Sitzung) ----
/// <summary>Reason steht hier als Text des Agenten; die Seite zeigt ihn so.</summary>
internal sealed record McpProposalDto(Guid Id, string Client, Guid Host, string HostName, string Action, string? Target, string? TargetName, int? Lines, string? Reason, string State, string? ResultCode, DateTimeOffset CreatedAt, DateTimeOffset? DecidedAt, DateTimeOffset ExpiresAt);
internal sealed record McpProposalsDto(McpProposalDto[] Open, McpProposalDto[] Decided);
/// <summary>Die Stufe der Bestaetigung wie beim Aktionsblatt (ConfirmLevel/ConfirmMode/Warnungen); Problem: ein Code, wenn die Aktion jetzt nicht moeglich ist (Host nicht erreichbar, Ziel weg ...).</summary>
internal sealed record McpProposalDetailDto(McpProposalDto Proposal, string? Problem, string? ConfirmLevel, string? ConfirmMode, string? ConfirmWarn, string? ConfirmCritical, string? TypeToConfirm, string[]? Warnings, ActionOptions? Options);
internal sealed record McpApproveRequest(bool? Acknowledged, string? Typed, bool? Full);
internal sealed record McpApproved(string Job, string State);

// ---- Antworten der Werkzeuge (/api/mcp/v1) ----
internal sealed record McpHostEntry(Guid Id, string Name, string State, bool Online, string? Hostname, string? Os, string? AgentVersion, string? Platform, string[] Caps);
internal sealed record McpHostsAnswer(McpHostEntry[] Hosts);
internal sealed record McpHistoryEntry(DateTimeOffset At, string User, string Action, string? Target, string Event, string? Detail);
internal sealed record McpHistoryAnswer(string Host, McpHistoryEntry[] Entries);
internal sealed record McpAlertEntry(DateTimeOffset At, string Host, string Rule, string Kind, string? Detail);
internal sealed record McpAlertsAnswer(McpAlertEntry[] Alerts);
internal sealed record McpProposedAnswer(string Proposal, string State, DateTimeOffset ExpiresAt);
internal sealed record McpJobAnswer(string State, int? Done, int? Total, string[] Tail, string? Error, bool RebootRequired);
internal sealed record McpProposalStateAnswer(string Proposal, string Action, string Host, string? Target, string State, DateTimeOffset CreatedAt, DateTimeOffset? DecidedAt, string? ResultCode, McpJobAnswer? Job);
internal sealed record McpLogsAnswer(string Host, string Target, string[] Lines);
internal sealed record McpToolError(string Error, string? Message = null);

/// <summary>JSON ohne Reflection fuer den Zugang der KI-Agenten (eigener Kontext, damit AppJson und AiJson unberuehrt bleiben). Die Typen der Host-Seite kommen aus AppJson.</summary>
[JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase, DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull)]
[JsonSerializable(typeof(McpClientRequest))]
[JsonSerializable(typeof(McpStateDto))]
[JsonSerializable(typeof(McpCreatedDto))]
[JsonSerializable(typeof(McpKeyDto))]
[JsonSerializable(typeof(McpCallsDto))]
[JsonSerializable(typeof(McpHostsAnswer))]
[JsonSerializable(typeof(McpHistoryAnswer))]
[JsonSerializable(typeof(McpAlertsAnswer))]
[JsonSerializable(typeof(McpToolError))]
[JsonSerializable(typeof(McpProposedAnswer))]
[JsonSerializable(typeof(McpProposalStateAnswer))]
[JsonSerializable(typeof(McpLogsAnswer))]
[JsonSerializable(typeof(McpProposalsDto))]
[JsonSerializable(typeof(McpProposalDetailDto))]
[JsonSerializable(typeof(McpApproveRequest))]
[JsonSerializable(typeof(McpApproved))]
[JsonSerializable(typeof(EnabledRequest))]
[JsonSerializable(typeof(ActiveRequest))]
[JsonSerializable(typeof(ErrorBody))]
internal sealed partial class McpJson : JsonSerializerContext;

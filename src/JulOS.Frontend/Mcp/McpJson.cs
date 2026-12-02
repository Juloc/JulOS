using System.Text.Json.Serialization;
using JulOS.Frontend.Ai;
using JulOS.Frontend.Auth;

namespace JulOS.Frontend.Mcp;

// ---- Verwaltung in den Einstellungen (/api/mcp, hinter Sitzung) ----
internal sealed record McpHostRef(Guid Host, string? Level);
internal sealed record McpClientRequest(string? Name, DateTimeOffset? ExpiresAt, McpHostRef[]? Hosts);
internal sealed record McpClientHostDto(Guid Host, string Name, string Level);
internal sealed record McpClientDto(Guid Id, string Name, string KeyHint, bool Active, DateTimeOffset? ExpiresAt, bool Expired, DateTimeOffset CreatedAt, DateTimeOffset? LastUsedAt, McpClientHostDto[] Hosts, bool Via = false);
internal sealed record McpHostOption(Guid Id, string Name);
internal sealed record McpStateDto(bool Enabled, int RatePerMinute, McpClientDto[] Clients, McpHostOption[] Hosts);
internal sealed record McpCreatedDto(McpClientDto Client, string Key);
internal sealed record McpKeyDto(string Key);
internal sealed record McpCallDto(DateTimeOffset At, string Client, string Tool, string? Host, string Result);
internal sealed record McpCallsDto(McpCallDto[] Calls);

// ---- Antworten der Werkzeuge (/api/mcp/v1) ----
internal sealed record McpHostEntry(Guid Id, string Name, string State, bool Online, string? Hostname, string? Os, string? AgentVersion, string? Platform, string[] Caps);
internal sealed record McpHostsAnswer(McpHostEntry[] Hosts);
internal sealed record McpHistoryEntry(DateTimeOffset At, string User, string Action, string? Target, string Event, string? Detail);
internal sealed record McpHistoryAnswer(string Host, McpHistoryEntry[] Entries);
internal sealed record McpAlertEntry(DateTimeOffset At, string Host, string Rule, string Kind, string? Detail);
internal sealed record McpAlertsAnswer(McpAlertEntry[] Alerts);
internal sealed record McpToolError(string Error, string? Message = null);
internal sealed record McpTerminalEntry(string Id, string Connection, string Host, int Cols, int Rows, DateTimeOffset Since, DateTimeOffset Until);
internal sealed record McpTerminalsAnswer(McpTerminalEntry[] Terminals);
internal sealed record McpCursor(int Row, int Col);
internal sealed record McpScreenAnswer(string Terminal, string Mode, int Cols, int Rows, bool Alternate, McpCursor Cursor, string[] Lines, bool PasswordPrompt);
internal sealed record McpLinesAnswer(string Terminal, string Mode, string[] Lines, string Current, long Skipped, bool Truncated, bool Alternate, McpCursor Cursor, bool PasswordPrompt, string? Reason = null, string? Hint = null);
internal sealed record McpSentAnswer(string Terminal, int Bytes);

// ---- Teilen eines Terminals (/api/mcp/terminals, hinter Sitzung) ----
internal sealed record TerminalShareRequest(Guid? Connection, string? Sid, Guid? Client, int? Minutes);
internal sealed record TerminalShareDto(string Id, string Client, DateTimeOffset Until);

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
[JsonSerializable(typeof(McpTerminalsAnswer))]
[JsonSerializable(typeof(McpScreenAnswer))]
[JsonSerializable(typeof(McpLinesAnswer))]
[JsonSerializable(typeof(McpSentAnswer))]
[JsonSerializable(typeof(TerminalShareRequest))]
[JsonSerializable(typeof(TerminalShareDto))]
[JsonSerializable(typeof(EnabledRequest))]
[JsonSerializable(typeof(ActiveRequest))]
[JsonSerializable(typeof(ErrorBody))]
internal sealed partial class McpJson : JsonSerializerContext;

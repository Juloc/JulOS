using System.Text.Json;
using System.Text.Json.Serialization;

namespace JulOS.Frontend.Mcp;

// ---- The key doors for hub statements and approvals (/api/tools/v1/statement and below, docs/TOOL-STATEMENTS.md) ----
// Requests. Missing fields are null: each is checked by the door. Arguments are raw JSON, hashed by JulOS itself.
internal sealed record StatementRequest(Guid? Sub, string? App, string? Kind, string? Tool, JsonElement? Arguments, bool? Outside, Guid? Proposal);
internal sealed record ProposalRequest(Guid? Sub, string? App, string? Kind, string? Tool, string? Title, string? Danger, JsonElement? Arguments, string? Preview, string? Reason);
internal sealed record EndRequest(string? Code);

// Answers
internal sealed record StatementResponse(string Statement, string Mode, DateTimeOffset ExpiresAt);
internal sealed record ProposalResponse(Guid Proposal, string State, string Notified);
internal sealed record ProposalStateResponse(string State, bool Gone, DateTimeOffset? DecidedAt, DateTimeOffset? UsableUntil, string? ResultCode);
internal sealed record ProposalValuesResponse(string Tool, JsonElement Arguments);
internal sealed record DoorErrorDto(string Code, string Message);
internal sealed record DoorErrorBody(DoorErrorDto Error);

// ---- The person's side (/api/mcp/approvals, behind the session) ----
internal sealed record ApprovalDto(Guid Id, string Client, string App, string Tool, string? Title, string Danger, string Fingerprint, string State, bool Gone, bool Stp, string? ResultCode,
    DateTimeOffset CreatedAt, DateTimeOffset? DecidedAt, DateTimeOffset? UsableUntil);
internal sealed record ApprovalListDto(ApprovalDto[] Open, ApprovalDto[] Recent);
/// <summary>The sheet: the values exactly as they will be sent (raw JSON text; the page shows them as text only), what the app and the agent said (relayed, unchecked), and whether Allow needs the second factor.</summary>
internal sealed record ApprovalDetailDto(ApprovalDto Approval, string? Values, string? Preview, string? Reason, string ClientKind, bool NeedsSecondFactor);
internal sealed record ApproveRequest(string? Fingerprint);
internal sealed record DenyRequest(bool? Stop);
internal sealed record AppLevelRequest(string? Level);

/// <summary>JSON without reflection for the statement doors and the approvals (own context, so the others stay untouched). The tests run with reflection and would not notice a missing type: every serialisation passes its type info.</summary>
[JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase, DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull)]
[JsonSerializable(typeof(StatementRequest))]
[JsonSerializable(typeof(ProposalRequest))]
[JsonSerializable(typeof(EndRequest))]
[JsonSerializable(typeof(StatementResponse))]
[JsonSerializable(typeof(ProposalResponse))]
[JsonSerializable(typeof(ProposalStateResponse))]
[JsonSerializable(typeof(ProposalValuesResponse))]
[JsonSerializable(typeof(DoorErrorBody))]
[JsonSerializable(typeof(ApprovalDto))]
[JsonSerializable(typeof(ApprovalListDto))]
[JsonSerializable(typeof(ApprovalDetailDto))]
[JsonSerializable(typeof(ApproveRequest))]
[JsonSerializable(typeof(DenyRequest))]
[JsonSerializable(typeof(AppLevelRequest))]
internal sealed partial class StatementJson : JsonSerializerContext;

namespace JulOS.Hub;

// What the signing of a tool statement takes and gives (ToolSigner). They moved here from CentreRecords with the signer, because the sign-in service signs the statements (docs/SIGNIN-SERVICE.md).

/// <summary>What the door of the statements asks the centre to sign for ONE tool call (all of it decided by the door from JulOS's own records, never taken from the AI app): see <see cref="ToolStatementClaims"/>.</summary>
public sealed record ToolStatementRequest(Guid Sub, string Audience, string Azp, string ClientId, string ClientName, string Tool, string Args, ToolMode Mode, string? Chat = null, string? ForApp = null, DateTimeOffset? ChatEnds = null, bool Card = false);

/// <summary>A signed statement and when it ends.</summary>
public sealed record ToolStatement(string Jwt, ToolMode Mode, DateTimeOffset ExpiresAt);

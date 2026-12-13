using Base.Core;
using Base.Service;

namespace JulOS.Hub;

/// <summary>
/// Signs the statement of the hub for one tool call of the <c>ai</c> app (moved from the old <c>McpStatementDoor.StatementAsync</c>, docs/TOOL-STATEMENTS.md): a <c>tool+jwt</c> with the key of the centre that a base app's tool door accepts
/// (<c>HubTokens.ValidateStatementAsync</c>: its <c>typ</c>, signature, issuer, audience, lifetime and claims). It is the signing step ONLY. Everything that decides WHAT may be signed belongs to the door that calls it (<c>RequestToolStatement</c>, step 4, which signs through the same <see cref="ToolSigner"/>)
/// with the tables it reads (the key of the AI app and its scope, the connected app, the client with its level and trust, the person by sub, the approvals and the yes for a chat): who the call is for, that the person has a role in that app, the mode (<see cref="ToolModeRules"/>), the fingerprint of the arguments.
/// This service signs exactly what it is given, after it checked every claim's SHAPE as the base's reader will (so it never signs what the reader would refuse, and never <c>stp</c> without <c>approved</c>); it reads nothing of a person. Area Door: no session, no caller, no address of its
/// own yet. Execute: the signing key is cached in the server's memory and its store owns its connections.
/// </summary>
[NoTool("a door of the sign-in centre, never a tool (TOOL-04)")]
public sealed class SignToolStatement(ToolSigner signer) : Service<ToolStatementRequest, ToolStatement>
{
    public override ServiceInfo Info => ServiceInfo.Door(Op.Execute);

    protected override Error? Validate(ToolStatementRequest input) => signer.Check(input);

    protected override ValueTask<Result<ToolStatement>> Run(Call<ToolStatementRequest> c) => signer.SignAsync(c.In, c.Ct);
}

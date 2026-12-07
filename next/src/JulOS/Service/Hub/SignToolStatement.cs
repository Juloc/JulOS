using System.Text.RegularExpressions;
using Base.Core;
using Base.Service;

namespace JulOS.Hub;

/// <summary>
/// Signs the statement of the hub for one tool call of the <c>ai</c> app (moved from the old <c>McpStatementDoor.StatementAsync</c>, docs/TOOL-STATEMENTS.md): a <c>tool+jwt</c> with the key of the centre that a base app's tool door accepts
/// (<c>HubTokens.ValidateStatementAsync</c>: its <c>typ</c>, signature, issuer, audience, lifetime and claims). It is the signing step ONLY. Everything that decides WHAT may be signed belongs to the door that calls it, which comes with step 4 together with the tables it reads
/// (the key of the AI app and its scope, the connected app, the client with its level and trust, the person by sub, the approvals): who the call is for, that the person has a role in that app, the mode (<see cref="ToolModeRules"/>), the fingerprint of the arguments.
/// This service signs exactly what it is given, after it checked every claim's SHAPE as the base's reader will (so it never signs what the reader would refuse, and never <c>stp</c> without <c>approved</c>); it reads nothing of a person. Area Door: no session, no caller, no address of its
/// own yet. Execute: the signing key is cached in the server's memory and its store owns its connections.
/// </summary>
[NoTool("a door of the sign-in centre, never a tool (TOOL-04)")]
public sealed partial class SignToolStatement(IssuerCentre centre, IssuerKeys keys, TimeProvider clock) : Service<ToolStatementRequest, ToolStatement>
{
    [GeneratedRegex("^[A-Za-z0-9_-]{1,64}$")] private static partial Regex ClientShape();
    [GeneratedRegex("^[A-Za-z0-9_.:/-]{1,64}$")] private static partial Regex ToolShape();
    [GeneratedRegex("^[A-Za-z0-9_-]{43}$")] private static partial Regex ArgsShape();

    public override ServiceInfo Info => ServiceInfo.Door(Op.Execute);

    protected override Error? Validate(ToolStatementRequest input)
    {
        var v = new Validator();
        if (input.Sub == Guid.Empty) v.Fail("sub", Validator.Required);
        if (IssuerRules.UriProblem(input.Audience) is not null) v.Fail("audience", Validator.NotValid);
        v.Text("azp", input.Azp, 100);
        if (!ClientShape().IsMatch(input.ClientId ?? "")) v.Fail("client_id", Validator.NotValid);
        v.Text("client_name", input.ClientName, 100);
        if (!ToolShape().IsMatch(input.Tool ?? "")) v.Fail("tool", Validator.NotValid);
        if (!ArgsShape().IsMatch(input.Args ?? "")) v.Fail("args", Validator.NotValid);
        if (!Enum.IsDefined(input.Mode)) v.Fail("mode", Validator.NotValid);
        if (input.Stp && input.Mode != ToolMode.Approved) v.Fail("stp", Validator.NotValid);
        return v.Error;
    }

    protected override async ValueTask<Result<ToolStatement>> Run(Call<ToolStatementRequest> c)
    {
        if (await centre.StateAsync(c.Ct) is not { Ready: true, Issuer: { } issuer }) return Unavailable.Error;
        Microsoft.IdentityModel.Tokens.SecurityKey key;
        try { key = await keys.ActiveAsync(c.Ct); }
        catch (IssuerKeysUnusableException) { return Unavailable.Error; }
        var r = c.In;
        var now = clock.GetUtcNow();
        var claims = new ToolStatementClaims(issuer, r.Audience, r.Sub.ToString(), r.Azp, r.ClientId, r.ClientName, r.Tool, r.Args, ToolModeRules.Word(r.Mode), r.Stp, IssuerRules.NewJti(), now);
        return new ToolStatement(IssuerTokens.CreateToolStatement(claims, key), r.Mode, now + IssuerTokens.ToolStatementLifetime);
    }
}

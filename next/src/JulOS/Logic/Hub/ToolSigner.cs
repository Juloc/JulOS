using System.Text.RegularExpressions;
using Base.Core;

namespace JulOS.Hub;

/// <summary>
/// The signing of the hub's statement for one tool call and the check of its claims' SHAPE, as the base's reader will check them (so JulOS never signs what the reader would refuse, and never <c>stp</c> without <c>approved</c>). It reads nothing of a person: what may
/// be signed is decided by the door (<c>RequestToolStatement</c>, decisions 22 to 27) and by the service <see cref="SignToolStatement"/> for a caller that decides itself. One class so the two cannot drift. The signing key is cached in the server's memory and its store
/// owns its connections.
/// </summary>
public sealed partial class ToolSigner(IssuerCentre centre, IssuerKeys keys, TimeProvider clock)
{
    [GeneratedRegex("^[A-Za-z0-9_-]{1,64}$")] private static partial Regex ClientShape();
    [GeneratedRegex("^[A-Za-z0-9_.:/-]{1,64}$")] private static partial Regex ToolShape();
    [GeneratedRegex("^[A-Za-z0-9_-]{43}$")] private static partial Regex ArgsShape();
    [GeneratedRegex("^[A-Za-z0-9_-]{1,64}$")] private static partial Regex ChatShape();
    [GeneratedRegex("^[a-z0-9][a-z0-9_-]{0,63}$")] private static partial Regex AppShape();

    public Error? Check(ToolStatementRequest input)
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
        // the mode chat names the chat, the app the yes is for and its end (at most 24 hours: the base's reader refuses more), and nothing else may carry them
        if (input.Mode == ToolMode.Chat)
        {
            if (!ChatShape().IsMatch(input.Chat ?? "")) v.Fail("chat", Validator.NotValid);
            if (!AppShape().IsMatch(input.ForApp ?? "")) v.Fail("app", Validator.NotValid);
            if (input.ChatEnds is not { } ends || ends <= clock.GetUtcNow() || ends > clock.GetUtcNow().AddHours(24)) v.Fail("cex", Validator.NotValid);
            if (input.Stp) v.Fail("stp", Validator.NotValid);
        }
        else if (input.Chat is not null || input.ForApp is not null || input.ChatEnds is not null) v.Fail("chat", Validator.NotValid);
        return v.Error;
    }

    public async ValueTask<Result<ToolStatement>> SignAsync(ToolStatementRequest r, CancellationToken ct)
    {
        if (await centre.StateAsync(ct) is not { Ready: true, Issuer: { } issuer }) return Unavailable.Error;
        Microsoft.IdentityModel.Tokens.SecurityKey key;
        try { key = await keys.ActiveAsync(ct); }
        catch (IssuerKeysUnusableException) { return Unavailable.Error; }
        var now = clock.GetUtcNow();
        var claims = new ToolStatementClaims(issuer, r.Audience, r.Sub.ToString(), r.Azp, r.ClientId, r.ClientName, r.Tool, r.Args, ToolModeRules.Word(r.Mode), r.Stp, IssuerRules.NewJti(), now, r.Chat, r.ForApp, r.ChatEnds);
        return new ToolStatement(IssuerTokens.CreateToolStatement(claims, key), r.Mode, now + IssuerTokens.ToolStatementLifetime);
    }
}

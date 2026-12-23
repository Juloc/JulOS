using System.Text.Json;
using Base.Core;
using Base.Service;
using Base.Web;
using JulOS.Hub;

namespace JulOS.Tools;

/// <summary>
/// The door of the hub's statements (<c>POST /api/tools/v1/statement</c>; moved from the old <c>McpStatementDoor.StatementAsync</c>, docs/TOOL-STATEMENTS.md, decisions 22 to 27): signs the statement for ONE call of an app's tool. The AI app never picks a mode,
/// a person or a hash: JulOS finds the person from <c>sub</c> (and says "not found" for every reason), the client from its own records, the fingerprint from the arguments the AI app sends and the mode from <see cref="ToolModeRules.Decide"/>: a given and still usable approval
/// is <c>approved</c> (taken once, for exactly this call, or the call is refused: never a quiet lower mode), the person's "yes for this chat" is <c>chat</c> (the same person, client, app and chat, not ended, not over: decision 22), the rest as before.
/// A write service of the area Door: the checks, the taking of the approval, the use of the chat's yes, the history line and the signing are ONE transaction, so a statement that could not be signed leaves the approval unused. A refusal is an answer (a
/// <see cref="DoorRefusal"/>), not an error, because the history line it wrote must stay. Nothing here logs or stores a value: the history holds names and result codes only.
/// </summary>
[NoTool("a door of the sign-in centre for the AI app, never a tool (TOOL-04)")]
public sealed class RequestToolStatement(ToolSigner signer, TimeProvider clock) : Service<StatementAsk, DoorAnswer<StatementAnswer>>
{
    public override ServiceInfo Info => ServiceInfo.Door(Op.Write);

    /// <summary>How long a statement of an automatic client lives as a "yes for this chat" (decision 139).</summary>
    public static readonly TimeSpan AutoLife = TimeSpan.FromMinutes(15);


    /// <summary>The arguments as JulOS will hash them: the fingerprint, or the refusal. Nothing is made of arguments JulOS cannot hash.</summary>
    internal static (string? Fingerprint, string? Json, DoorRefusal? Refusal) Hash(JsonElement? arguments)
    {
        var a = arguments ?? default;
        try
        {
            // the base's own fingerprint (TOOL-03, base decision 578), so the statement names what the app's door computes; the door also makes the full check of the arguments (twins, numbers, the tool's field names, decision 352) on every call
            return (ToolArgs.Fingerprint(a), a.ValueKind is JsonValueKind.Undefined or JsonValueKind.Null ? "{}" : a.GetRawText(), null);
        }
        catch (FormatException e) { return (null, null, new(400, "bad_args", e.Message)); }
    }

    private static DoorAnswer<StatementAnswer> No(DoorRefusal r) => DoorAnswer<StatementAnswer>.No(r);

    protected override async ValueTask<Result<DoorAnswer<StatementAnswer>>> Run(Call<StatementAsk> c)
    {
        var ask = c.In;
        var ct = c.Ct;
        if (!ToolRules.IsTool(ask.Tool)) return No(new DoorRefusal(400, "bad_request", "tool is missing or not a tool name (1 to 64 characters: A-Z a-z 0-9 _ . : / -)."));
        if (ask.Chat is not null && !ToolRules.IsChat(ask.Chat)) return No(new DoorRefusal(400, "bad_request", "chat is not 1 to 64 characters of A-Z a-z 0-9 _ -."));
        var (fingerprint, _, badArgs) = Hash(ask.Arguments);
        if (badArgs is not null) return No(badArgs);

        var (call, refused) = await ToolCallers.ResolveAsync(c.Tx, ask.Caller, ask.Sub, ask.App, ask.Kind, ct);
        if (refused is not null) return No(refused);
        var (target, client) = (call!.Target, call.Client);
        var viaClient = ask.Caller.ClientId;
        var tool = ask.Tool!;
        async ValueTask<DoorAnswer<StatementAnswer>> Refuse(string code, DoorRefusal refusal) { await ToolStore.AuditAsync(c.Tx, client.UserId, client.Name, tool, target.AppName, code, ct); return No(refusal); }
        var level = client.LevelIn(target.AppId);
        if (level == ClientLevel.None) return await Refuse("not_permitted", new(403, "not_permitted", "This client may not use this app."));

        // a tool that gives something to the outside (decision 147, the app's _meta.outside, told by the AI app) looks at NO grant and at no card's yes: only a sheet's approval of exactly these values runs it. An AI app that does not say it is taken as "no" (docs/TOOL-STATEMENTS.md)
        var goesOut = ask.GoesOut == true;
        var now = clock.GetUtcNow();
        var isMethod = ToolModeRules.IsMethod(tool);
        ProposalRow? taken = null;
        if (ask.Proposal is { } proposalId)
        {
            // a given approval is never quietly replaced by a lower mode: it is taken for exactly this call, or the call is refused
            if (isMethod) return No(new DoorRefusal(400, "bad_request", "A method has no approval."));
            if (level == ClientLevel.Propose) taken = await ToolProposals.TakeApprovedAsync(c.Tx, proposalId, target.UserId, client.Id, target.AppId, tool, fingerprint!, goesOut, now, ct);
            if (taken is null) return await Refuse("approval_not_usable", new(409, "approval_not_usable", "The approval cannot be used for this call."));
        }
        // the person's "yes for this chat": only for a call of a tool at level propose, without an approval of its own, and only while it lasts. The two kinds never stand for each other (decision 121): a tool the list names as session-grantable
        // looks ONLY at a grant of exactly that tool and never at the normal grant; every other tool looks only at the normal one. A tool grant makes the statement an Approved one for exactly these arguments (the fingerprint below), a normal one the mode chat.
        var canAsk = ask.Chat is not null && !isMethod && !goesOut && taken is null && level == ClientLevel.Propose;
        // the lookup and the use are ONE statement (ChatGrants.TakeAsync): a grant that ends in the same moment is used before its end or not at all
        var session = canAsk && await ToolStore.SessionGrantableAsync(c.Tx, target.AppId, tool, ct);
        // a session grant signs a DANGEROUS call, so it is the stricter of the rules: a call that may carry outside text (the default when the AI app does not say) from a client the person does not trust always gets a sheet, as an agent's write is never freed then
        var sessionAllowed = session && (client.Trusted || !(ask.Outside ?? true));
        DateTimeOffset? sessionEnds = sessionAllowed ? await ChatGrants.TakeAsync(c.Tx, target.UserId, client.Id, target.AppId, ask.Chat!, tool, now, ct) : null;
        DateTimeOffset? chatEnds = canAsk && !session ? await ChatGrants.TakeAsync(c.Tx, target.UserId, client.Id, target.AppId, ask.Chat!, null, now, ct) : null;
        var mode = ToolModeRules.Decide(isMethod, level, client.Kind, ask.Outside ?? true, client.Trusted, taken is not null || sessionEnds is not null, chatEnds is not null, client.Auto, goesOut);
        // an automatic client without a stored yes of the person (decision 139): the statement is for the chat the AI app named, or "auto", and ends in 15 minutes (the base wants at most 24 hours); a stored yes keeps its own end
        var autoOnly = mode == ToolMode.Chat && chatEnds is null;

        // no stp: the person's press is the confirmation of a dangerous call too (decision 575 of the base, which ignores the claim). An approval that came from a suggestion card says via "card" (decision 110): the base refuses such a yes for a dangerous tool
        var request = new ToolStatementRequest(ask.Sub!.Value, target.Origin, ToolRules.Azp, viaClient, client.Name, tool, fingerprint!, mode,
            mode == ToolMode.Chat ? ask.Chat ?? "auto" : null, mode == ToolMode.Chat ? target.ToolAppId : null, mode == ToolMode.Chat ? chatEnds ?? now + AutoLife : null, taken?.Card == true && mode == ToolMode.Approved);
        // an ERROR, not a refusal: the transaction is rolled back, so a statement that could not be signed leaves the approval unused
        if (signer.Check(request) is not null) return Unavailable.Error;
        var signed = await signer.SignAsync(request, ct);
        if (!signed.Ok) return signed.Error!;
        await ToolStore.TouchClientAsync(c.Tx, client.Id, now, ct);
        await ToolStore.AuditAsync(c.Tx, client.UserId, client.Name, tool, target.AppName, "stmt:" + ToolModeRules.Word(mode) + (sessionEnds is not null ? ":session" : autoOnly ? ":auto" : ""), ct);
        return DoorAnswer<StatementAnswer>.Yes(new StatementAnswer(signed.Value.Jwt, ToolModeRules.Word(mode), signed.Value.ExpiresAt));
    }
}

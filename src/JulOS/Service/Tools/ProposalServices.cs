using System.Text;
using Base.Accounts;
using Base.Core;
using Base.Data;
using Base.Service;
using JulOS.Hub;
using Npgsql;

namespace JulOS.Tools;

// The key doors of the approvals of the AI app's clients (docs/TOOL-STATEMENTS.md, moved from the old McpStatementDoor): an agent asks the person to approve a write (propose), asks how it stands (state, a long poll), says it stopped waiting (gone), takes the
// approved values of a request whose agent left (values, once) and says it is done (end). They are services of the area Door: they run only behind the check of the door of the key (the AI app's key, SEC-07), they get no caller. Each is a write over its own transaction
// (the history line and the change stand or fall together) except the long poll, which is an Execute service and holds no connection while it waits. A refusal is an ANSWER (<see cref="DoorRefusal"/>): the history line it wrote must stay.

internal static class ProposalDoor
{
    public static readonly DoorRefusal NotFound = new(404, "not_found", "Not found.");

    /// <summary>The client of the AI app's client id, and one of ITS proposals; another client's request is "not found", like an unknown one.</summary>
    public static async ValueTask<(ToolClient? Client, ProposalRow? Row)> OwnAsync(SqlTx tx, ToolCaller caller, Guid id, CancellationToken ct)
    {
        var client = await ToolStore.FindClientAsync(tx, caller.ClientId, ct);
        var row = client is null ? null : await ToolProposals.GetForClientAsync(tx, client.Id, id, ct);
        return row is null ? (null, null) : (client, row);
    }
}

/// <summary>
/// <c>POST /api/tools/v1/proposals</c>: an agent asks the person to approve a write. The request waits until the person answers; it never expires while waiting. The values are hashed and sealed here (the AI app keeps none), the danger is the AI app's word (not trusted: it chooses the words of the sheet and the
/// "for this chat" button, nothing else; the app's own gate knows which tool is dangerous), a critical tool is never proposed. <c>chat</c> (the derived id of the chat of the call, none for the worker) is kept with the request so the person can say yes for the whole chat.
/// <para>
/// <c>kind: "card"</c> with <c>card: {id, confirmedAt}</c> (decision 110) is the press of a suggestion card in the AI app: after the same checks as any request (the client's level in the app is the person's right to the tool), a fresh press (at most 60 seconds old, <c>400 card_stale</c>)
/// and a card id this client has not used before (<c>409 card_used</c>), the request is approved at once and the statement for it says <c>via "card"</c> (answer state <c>approved</c>, history line <c>tool.card</c>). A request marked dangerous, a person who switched cards off (decision 111) and the 31st press of a person
/// in an hour, are NOT approved: they wait for the person's own approval like any request (answer state <c>waiting</c>), and the card id is spent all the same.
/// </para>
/// </summary>
[NoTool("a door of the sign-in centre for the AI app, never a tool (TOOL-04)")]
public sealed class ProposeToolCall(ToolProposals proposals, AuditStore audit, TimeProvider clock) : Service<ProposeAsk, DoorAnswer<ProposalMade>>
{
    public override ServiceInfo Info => ServiceInfo.Door(Op.Write);

    private static DoorAnswer<ProposalMade> No(DoorRefusal r) => DoorAnswer<ProposalMade>.No(r);

    protected override async ValueTask<Result<DoorAnswer<ProposalMade>>> Run(Call<ProposeAsk> c)
    {
        var ask = c.In;
        var ct = c.Ct;
        if (!ToolRules.IsTool(ask.Tool) || ToolModeRules.IsMethod(ask.Tool!)) return No(new DoorRefusal(400, "bad_request", "tool is missing or not a tool name."));
        if (ask.Danger == "critical") return No(new DoorRefusal(400, "critical_refused", "A critical tool is never run on an approval."));
        if (!ToolRules.IsDanger(ask.Danger)) return No(new DoorRefusal(400, "bad_request", "danger must be routine or dangerous."));
        if (ask.Chat is not null && !ToolRules.IsChat(ask.Chat)) return No(new DoorRefusal(400, "bad_request", "chat is not 1 to 64 characters of A-Z a-z 0-9 _ -."));
        var isCard = ask.Kind == "card";
        if (isCard ? ask.Card is not { Id: { } cardId, ConfirmedAt: not null } || !ToolCards.IsId(cardId) : ask.Card is not null)
            return No(new DoorRefusal(400, "bad_request", "kind card needs card.id (1 to 64 characters of A-Z a-z 0-9 _ -) and card.confirmedAt (a time), and only kind card carries a card."));
        var (fingerprint, json, badArgs) = RequestToolStatement.Hash(ask.Arguments);
        if (badArgs is not null) return No(badArgs);
        if (Encoding.UTF8.GetByteCount(json!) > ToolProposals.MaxArgumentsBytes) return No(new DoorRefusal(400, "bad_args", "The arguments are larger than 64 KB."));

        // a card press comes from the AI app's own assistant: a client made by it is of that kind
        var (call, refused) = await ToolCallers.ResolveAsync(c.Tx, ask.Caller, ask.Sub, ask.App, isCard ? "assistant" : ask.Kind, ct);
        if (refused is not null) return No(refused);
        var (target, client) = (call!.Target, call.Client);
        var tool = ask.Tool!;
        if (client.LevelIn(target.AppId) != ClientLevel.Propose)
        {
            await ToolStore.AuditAsync(c.Tx, client.UserId, client.Name, tool, target.AppName, "not_permitted", ct);
            return No(new DoorRefusal(403, "not_permitted", "This client may not ask for writes in this app."));
        }
        var now = clock.GetUtcNow();
        if (isCard)
        {
            // after the right to the tool (nothing is stored for a client that may not ask); then the freshness; then the id, once; the person's lock makes the count of the hour and the insert one step
            if (!ToolCards.Fresh(ask.Card!.ConfirmedAt!.Value, now))
            {
                await ToolStore.AuditAsync(c.Tx, client.UserId, client.Name, tool, target.AppName, "propose:card_stale", ct);
                return No(new DoorRefusal(400, "card_stale", "The press is older than 60 seconds or in the future."));
            }
            await ToolCards.LockAsync(c.Tx, target.UserId, ct);
            if (!await ToolCards.TakeIdAsync(c.Tx, client.Id, ask.Card.Id!, target.UserId, now, ct))
            {
                await ToolStore.AuditAsync(c.Tx, client.UserId, client.Name, tool, target.AppName, "propose:card_used", ct);
                return No(new DoorRefusal(409, "card_used", "This card was used before."));
            }
        }
        var (result, row) = await proposals.AddAsync(c.Tx, target.UserId, client.Id, client.Name, target.AppId, target.AppName, tool, ask.Title, ask.Danger!, fingerprint!, json!, ask.Preview, ask.Reason, ask.Chat, ask.GoesOut, now, ct);
        if (result == ProposalAdd.Limit)
        {
            if (isCard) await ToolCards.ForgetAsync(c.Tx, client.Id, ask.Card!.Id!, ct);          // no request was made: the same card may be tried again
            await ToolStore.AuditAsync(c.Tx, client.UserId, client.Name, tool, target.AppName, "propose:limit", ct);
            return No(new DoorRefusal(429, "too_many_waiting", "Too many requests are waiting for the person.", 60));
        }
        // the press is the person's yes: a NEW request of a routine tool, inside the person's 30 an hour, is approved at once; anything else waits as a normal request (the base refuses via card for a dangerous tool anyway)
        // decision 111: a person who switched cards off (Settings, AI) gives no yes by a press: their card waits like any request (the id is spent, the statement has no via)
        if (isCard && result == ProposalAdd.Created && ask.Danger != "dangerous" && !ask.GoesOut && await ToolCards.EnabledForAsync(c.Tx, target.UserId, ct) && await ToolCards.ApprovedLastHourAsync(c.Tx, target.UserId, now, ct) < ToolCards.MaxPerHour
            && await ToolProposals.ApproveByCardAsync(c.Tx, target.UserId, row!.Id, now, ct) is { } approved)
        {
            await ToolCards.MarkImmediateAsync(c.Tx, client.Id, ask.Card!.Id!, ct);
            await ToolStore.AuditAsync(c.Tx, client.UserId, client.Name, tool, target.AppName, "propose:card", ct);
            var name = (await c.Tx.QueryAsync("select name from users where id = $1", r => r.GetString(0), ct, target.UserId)).First();
            await audit.AddAsync(c.Tx, name, "tool.card", null, $"{approved.Id}, {approved.AppName}, {approved.Tool}", ct);
            return DoorAnswer<ProposalMade>.Yes(new ProposalMade(approved.Id, approved.State, true));
        }
        if (result == ProposalAdd.Created) await ToolStore.AuditAsync(c.Tx, client.UserId, client.Name, tool, target.AppName, "propose:waiting", ct);
        // the person is told after this write has committed (the door does it, step 5b); the request stays on /approvals either way
        var created = result == ProposalAdd.Created;
        // the language the person chose travels with the notice, read here with the rest of the request (the notice class never opens a connection, SVC-01)
        var lang = created ? (await c.Tx.QueryAsync("select value #>> '{}' from user_settings where user_id = $1 and key = 'lang'", r => r.GetString(0), ct, target.UserId)).FirstOrDefault() : null;
        return DoorAnswer<ProposalMade>.Yes(new ProposalMade(row!.Id, row.State, created, created ? new ProposalNotice(target.UserId, client.Name, tool, target.AppName, lang) : null));
    }
}

/// <summary><c>POST /api/tools/v1/proposals/{id}/gone</c>: the agent stopped waiting. An Allow still runs the request (the AI app's worker does it).</summary>
[NoTool("a door of the sign-in centre for the AI app, never a tool (TOOL-04)")]
public sealed class MarkProposalGone : Service<ProposalAsk, DoorAnswer<ProposalEnded>>
{
    public override ServiceInfo Info => ServiceInfo.Door(Op.Write);

    protected override async ValueTask<Result<DoorAnswer<ProposalEnded>>> Run(Call<ProposalAsk> c)
    {
        var (client, row) = await ProposalDoor.OwnAsync(c.Tx, c.In.Caller, c.In.Id, c.Ct);
        if (row is null) return DoorAnswer<ProposalEnded>.No(ProposalDoor.NotFound);
        await ToolProposals.MarkGoneAsync(c.Tx, client!.Id, c.In.Id, c.Ct);
        if (row.State is "waiting" or "approved") await ToolStore.AuditAsync(c.Tx, client.UserId, client.Name, row.Tool, row.AppName, "propose:gone", c.Ct);
        return DoorAnswer<ProposalEnded>.Yes(new ProposalEnded(true));
    }
}

/// <summary><c>POST /api/tools/v1/proposals/{id}/values</c>: the approved values of a "gone" request, once, then wiped (for the AI app's worker).</summary>
[NoTool("a door of the sign-in centre for the AI app, never a tool (TOOL-04)")]
public sealed class TakeProposalValues(ToolProposals proposals, TimeProvider clock) : Service<ProposalAsk, DoorAnswer<ProposalValues>>
{
    public override ServiceInfo Info => ServiceInfo.Door(Op.Write);

    protected override async ValueTask<Result<DoorAnswer<ProposalValues>>> Run(Call<ProposalAsk> c)
    {
        var (client, row) = await ProposalDoor.OwnAsync(c.Tx, c.In.Caller, c.In.Id, c.Ct);
        if (row is null) return DoorAnswer<ProposalValues>.No(ProposalDoor.NotFound);
        if (await proposals.TakeValuesAsync(c.Tx, client!.Id, c.In.Id, clock.GetUtcNow(), c.Ct) is not { } taken)
            return DoorAnswer<ProposalValues>.No(new DoorRefusal(409, "values_not_available", "The values are not available (not gone, not approved, used up, or taken before)."));
        await ToolStore.AuditAsync(c.Tx, client.UserId, client.Name, row.Tool, row.AppName, "propose:values_taken", c.Ct);
        return DoorAnswer<ProposalValues>.Yes(new ProposalValues(taken.Tool, taken.Arguments));
    }
}

/// <summary><c>POST /api/tools/v1/proposals/{id}/end</c>: the AI app is done (a short code of the result, never an answer); the values are wiped. A second end is a no-op: the first counts.</summary>
[NoTool("a door of the sign-in centre for the AI app, never a tool (TOOL-04)")]
public sealed class EndProposal(TimeProvider clock) : Service<ProposalAsk, DoorAnswer<ProposalEnded>>
{
    public override ServiceInfo Info => ServiceInfo.Door(Op.Write);

    protected override async ValueTask<Result<DoorAnswer<ProposalEnded>>> Run(Call<ProposalAsk> c)
    {
        if (!ToolRules.IsCode(c.In.Code)) return DoorAnswer<ProposalEnded>.No(new DoorRefusal(400, "bad_request", "code is missing or not [a-z0-9_]{1,64}."));
        var (client, row) = await ProposalDoor.OwnAsync(c.Tx, c.In.Caller, c.In.Id, c.Ct);
        if (row is null) return DoorAnswer<ProposalEnded>.No(ProposalDoor.NotFound);
        if (await ToolProposals.EndAsync(c.Tx, client!.Id, c.In.Id, c.In.Code!, clock.GetUtcNow(), c.Ct) is { } ended)
            await ToolStore.AuditAsync(c.Tx, client.UserId, client.Name, row.Tool, row.AppName, "propose:" + ended.State, c.Ct);
        return DoorAnswer<ProposalEnded>.Yes(new ProposalEnded(true));
    }
}

/// <summary>
/// <c>GET /api/tools/v1/proposals/{id}?wait=</c>: the state of one request of the asking client (never values), as a long poll of up to 25 seconds: the answer comes when the state changes or the time is up. An Execute service of the area Door: it holds no connection
/// while it waits (each look is its own short read), so twenty open waits never starve the pool (<see cref="ToolRules.MaxOpenWaitsPerKey"/>: the door counts them per key).
/// </summary>
[NoTool("a door of the sign-in centre for the AI app, never a tool (TOOL-04)")]
public sealed class WaitProposalState(NpgsqlDataSource db, TimeProvider clock) : Service<ProposalAsk, DoorAnswer<ProposalState>>
{
    public override ServiceInfo Info => ServiceInfo.Door(Op.Execute);

    private async Task<ProposalRow?> LookAsync(ProposalAsk ask, CancellationToken ct) =>
        (await db.QueryAsync($"select {ToolProposals.Columns} from tool_proposals where id = $1 and client_id = (select id from tool_clients where via_client = $2)", ToolProposals.Read, ct, ask.Id, ask.Caller.ClientId)).FirstOrDefault();

    private static DoorAnswer<ProposalState> Said(ProposalRow row) => DoorAnswer<ProposalState>.Yes(new ProposalState(row.State, row.Gone, row.DecidedAt, row.UsableUntil, row.ResultCode));

    protected override async ValueTask<Result<DoorAnswer<ProposalState>>> Run(Call<ProposalAsk> c)
    {
        if (await LookAsync(c.In, c.Ct) is not { } row) return DoorAnswer<ProposalState>.No(ProposalDoor.NotFound);
        var wait = Math.Clamp(c.In.Wait, 0, ToolRules.MaxWaitSeconds);
        if (wait > 0 && row.State is "waiting" or "approved" or "used")
        {
            var until = clock.GetUtcNow().AddSeconds(wait);
            var first = row.State;
            while (row.State == first && clock.GetUtcNow() < until)
            {
                await Task.Delay(TimeSpan.FromSeconds(2), clock, c.Ct);
                row = await LookAsync(c.In, c.Ct) ?? row;
            }
        }
        return Said(row);
    }
}

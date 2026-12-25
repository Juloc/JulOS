using Base.Accounts;
using Base.Core;
using Base.Data;
using Base.Service;
using JulOS.Hub;

namespace JulOS.Tools;

// The person's side of the approvals (moved from the old McpApprovalEndpoints, decisions 22 to 27): the lists, the sheet of one request, Allow (once, for this chat), Deny. Every service names the person (user_id of the row) and
// answers "not there" for another person's row, an administrator's included. The history of security shows names and ids (tool.approve, tool.deny, tool.chat.grant), never a value.

/// <summary>Both lists of the person in ONE batch: the open requests (waiting, approved, used) and the finished ones, and how many permissions for a chat run. No values.</summary>
[NoTool("the approvals of an AI are the person's own to see, never an AI's tool (TOOL-04)")]
public sealed class ReadApprovals(TimeProvider clock, JulOS.Desktop.DeskMemory desk) : Service<None, ApprovalList>
{
    public override ServiceInfo Info => new(Op.Read, Permissions.Session);

    protected override async ValueTask<Result<ApprovalList>> Run(Call<None> c)
    {
        var batch = c.Sql.Batch();
        var open = batch.Add(ToolProposals.ListSql(true), ToolProposals.Read, c.UserId, ToolProposals.MaxWaitingPerPerson + 20);          // every waiting one is in it (they come first), and the ones on their way
        var recent = batch.Add(ToolProposals.ListSql(false), ToolProposals.Read, c.UserId, 30);
        var grants = batch.Add(ChatGrants.CountSql, r => r.GetInt32(0), c.UserId, clock.GetUtcNow());
        await batch.RunAsync(c.Ct);
        Approval Named(ProposalRow p) => p.ToApproval() with { App = desk.NameOf(p.AppId, p.AppName, c.Caller) };
        return new ApprovalList([.. open.Items.Select(Named)], [.. recent.Items.Select(Named)], grants.Items[0]);
    }
}

/// <summary>The sheet of one request in ONE batch: the values exactly as they will be sent (only while it waits or is approved), what the app and the agent said, the fingerprint the buttons echo, and whether "for this chat" is offered (a routine request with a chat, whose client may still ask for writes) or "for this session" (a dangerous request with a chat for a tool the list names, <see cref="ToolRules.SessionGrantable"/>, under the same rule).</summary>
[NoTool("the approvals of an AI are the person's own to see, never an AI's tool (TOOL-04)")]
public sealed class ReadApprovalSheet(ToolProposals proposals, JulOS.Desktop.DeskMemory desk) : Service<Guid, ApprovalSheet>
{
    public override ServiceInfo Info => new(Op.Read, Permissions.Session) { Secret = true };

    protected override async ValueTask<Result<ApprovalSheet>> Run(Call<Guid> c)
    {
        var batch = c.Sql.Batch();
        var row = batch.Add($"select {ToolProposals.Columns} from tool_proposals where id = $1 and user_id = $2", ToolProposals.Read, c.In, c.UserId);
        var sealedValues = batch.Add("select args_sealed from tool_proposals where id = $1 and user_id = $2 and state in ('waiting', 'approved') and args_sealed is not null", r => r.GetFieldValue<byte[]>(0), c.In, c.UserId);
        var client = batch.Add("""
            select k.kind, k.active, coalesce((select a.level from tool_client_apps a where a.client_id = k.id and a.app_id = p.app_id), case when k.auto then 'propose' else 'none' end)
            from tool_proposals p join tool_clients k on k.id = p.client_id where p.id = $1 and p.user_id = $2
            """, r => (Kind: r.GetString(0) == "assistant" ? ClientKind.Assistant : ClientKind.Agent, Active: r.GetBoolean(1), Level: ToolStore.Level(r.GetString(2))), c.In, c.UserId);
        var origins = batch.Add($"select g.origin, (select value #>> '{{}}' from instance_settings where key = 'store.dockerapp_origin') from ({ToolStore.TargetsSql}) g join tool_proposals p on p.app_id = g.app_id where p.id = $1 and p.user_id = $2", ToolStore.ReadSessionOrigins, c.In, c.UserId);
        await batch.RunAsync(c.Ct);
        if (row.Items.Count == 0) return ToolErrors.ApprovalMissing;
        var p = row.Items[0];
        var (kind, active, level) = client.Items.Count == 1 ? client.Items[0] : (ClientKind.Agent, false, ClientLevel.None);
        var canChat = p.State == "waiting" && !p.GoesOut && active && ToolRules.CanChat(p.Danger, p.Chat, level == ClientLevel.Propose);
        var canSession = p.State == "waiting" && !p.GoesOut && active && level == ClientLevel.Propose && Allowing.CanSession(p.Danger, p.Chat, origins.Items.Count == 1 && ToolRules.SessionGrantable(origins.Items[0].Origin, origins.Items[0].Docker, p.Tool));
        return new ApprovalSheet(p.ToApproval() with { App = desk.NameOf(p.AppId, p.AppName, c.Caller) }, p.Fingerprint, sealedValues.Items.Count == 1 ? proposals.Open(sealedValues.Items[0], p.Id) : null, p.Preview, p.Reason, kind, canChat, canSession);
    }
}

/// <summary>The checks every Allow shares, in the old order, and the change itself (inside the transaction of the service that calls it).</summary>
internal static class Allowing
{
    /// <summary>A request that may be allowed for a session: marked dangerous, from a chat, and a tool of the docker app that <see cref="ToolRules.SessionGrantable"/> names. The one rule the sheet and the service share.</summary>
    public static bool CanSession(string danger, string? chat, bool grantable) => danger == "dangerous" && chat is not null && grantable;

    public static async ValueTask<Result<ProposalRow>> ApproveAsync(Call<ApprovalChoice> c, bool forChat, AuditStore audit, TimeProvider clock, bool forSession = false)
    {
        var (tx, ct, now) = (c.Tx, c.Ct, clock.GetUtcNow());
        if (c.In.Fingerprint is not { Length: 43 }) return ToolErrors.Field("fingerprint", "tool.fingerprint");
        if (await ToolProposals.GetAsync(tx, c.UserId, c.In.Id, ct) is not { } p) return ToolErrors.ApprovalMissing;
        if (p.State != "waiting") return ToolErrors.NotWaiting;
        if (!System.Security.Cryptography.CryptographicOperations.FixedTimeEquals(System.Text.Encoding.UTF8.GetBytes(p.Fingerprint), System.Text.Encoding.UTF8.GetBytes(c.In.Fingerprint))) return ToolErrors.FingerprintChanged;
        // the client must still be there, active, and at level propose for this app: a lowered level or a blocked client ends the request, so a late Allow runs nothing
        if (p.ClientId is not { } clientId || await ToolStore.ClientOfAsync(tx, c.UserId, clientId, ct) is not { Active: true } client) return ToolErrors.ClientInactive;
        if (client.LevelIn(p.AppId) != ClientLevel.Propose) return ToolErrors.LevelChanged;
        // the button is the confirmation, for a dangerous request too (decision 575 of the base): no second factor. A dangerous request is still never allowed for a chat (the next check)
        if (forChat && (p.GoesOut || !ToolRules.CanChat(p.Danger, p.Chat, true))) return ToolErrors.NoChat;
        if (forSession && (p.GoesOut || !CanSession(p.Danger, p.Chat, await ToolStore.SessionGrantableAsync(tx, p.AppId, p.Tool, ct)))) return ToolErrors.NoSession;
        if (await ToolProposals.ApproveAsync(tx, c.UserId, c.In.Id, c.In.Fingerprint, now, ct) is not { } approved) return ToolErrors.NotWaiting;
        await audit.AddAsync(tx, c.Caller.Name, "tool.approve", c.Client.Address, $"{approved.Id}, {approved.AppName}, {approved.Tool}{(approved.Danger == "dangerous" ? ", dangerous" : "")}{(forChat ? ", chat" : "")}{(forSession ? ", session" : "")}", ct);
        return approved;
    }
}

/// <summary>
/// Allow once: a request, routine or dangerous, becomes approved for exactly these values, to be used within 5 minutes. The button is the confirmation: a dangerous request asks for no second factor (decision 575 of the base; the app's own door runs an approved
/// dangerous call on the person's press). A dangerous request is never freed and never covered by a chat's yes (<see cref="ApproveToolCallForChat"/> refuses it).
/// </summary>
[NoTool("the approval of a tool call is the person's own step, never a tool (TOOL-04)")]
public sealed class ApproveToolCall(AuditStore audit, TimeProvider clock) : Service<ApprovalChoice, Approval>
{
    public override ServiceInfo Info => new(Op.Write, Permissions.Session);

    protected override async ValueTask<Result<Approval>> Run(Call<ApprovalChoice> c)
    {
        var r = await Allowing.ApproveAsync(c, false, audit, clock);
        return r.Ok ? r.Value.ToApproval() : r.Error!;
    }
}

/// <summary>
/// "For this chat" (decision 22): allows THIS request once, as Allow does, and gives the person's yes for the whole chat it came from: all normal (not dangerous) tools of this app for this chat of this client, until the chat ends and 24 hours at most. Only a routine request that
/// carries a chat, from a client that may still ask for writes in the app (the sheet offers the button under the same rule). Narrow on purpose: one app, one chat, one client; a dangerous tool is never covered (the base's gate of the app refuses it in the mode chat, and a dangerous request
/// has no such button). The yes is the person's own act: no "Really?" is asked, as for Allow once, because it only widens what a routine write may do for one chat.
/// </summary>
[NoTool("the approval of a tool call is the person's own step, never a tool (TOOL-04)")]
public sealed class ApproveToolCallForChat(AuditStore audit, TimeProvider clock) : Service<ApprovalChoice, Approval>
{
    public override ServiceInfo Info => new(Op.Write, Permissions.Session);

    protected override async ValueTask<Result<Approval>> Run(Call<ApprovalChoice> c)
    {
        var r = await Allowing.ApproveAsync(c, true, audit, clock);
        if (!r.Ok) return r.Error!;
        var p = r.Value;
        var ends = await ChatGrants.GrantAsync(c.Tx, c.UserId, p.ClientId!.Value, p.AppId, p.Chat!, null, clock.GetUtcNow(), c.Ct);
        await audit.AddAsync(c.Tx, c.Caller.Name, "tool.chat.grant", c.Client.Address, $"{p.ClientName}, {p.AppName}, until {ends:u}", c.Ct);
        return p.ToApproval();
    }
}

/// <summary>
/// "For this session" (decision 121): allows THIS dangerous request once, as Allow does, and gives the person's yes for later calls of that ONE tool of that ONE app in this chat of this client, until the chat ends and 24 hours at most. Only a dangerous request that
/// carries a chat, for a tool <see cref="ToolRules.SessionGrantable"/> names (the terminal of the docker app, recognised by its link origin), from a client that may still ask for writes in the app; every other request is refused (<c>tool.no_session</c>), so no other dangerous tool ever
/// gets it. The grant names the tool, so it covers no other tool and a "For this chat" covers none of it. The button is the person's own act, as for Allow once: no second factor. A later call is signed as Approved for the fingerprint of its own arguments
/// (<see cref="RequestToolStatement"/>), never as a blanket.
/// </summary>
[NoTool("the approval of a tool call is the person's own step, never a tool (TOOL-04)")]
public sealed class ApproveToolForSession(AuditStore audit, TimeProvider clock) : Service<ApprovalChoice, Approval>
{
    public override ServiceInfo Info => new(Op.Write, Permissions.Session);

    protected override async ValueTask<Result<Approval>> Run(Call<ApprovalChoice> c)
    {
        var r = await Allowing.ApproveAsync(c, false, audit, clock, forSession: true);
        if (!r.Ok) return r.Error!;
        var p = r.Value;
        var ends = await ChatGrants.GrantAsync(c.Tx, c.UserId, p.ClientId!.Value, p.AppId, p.Chat!, p.Tool, clock.GetUtcNow(), c.Ct);
        await audit.AddAsync(c.Tx, c.Caller.Name, "tool.session.grant", c.Client.Address, $"{p.ClientName}, {p.AppName}, {p.Tool}, until {ends:u}", c.Ct);
        return p.ToApproval();
    }
}

/// <summary>
/// Deny: a waiting or approved (unused) request ends as denied and its values are wiped. With <see cref="ApprovalChoice.Stop"/> the person also stops this client in this app: it goes back to read, its other open requests there are cancelled and its permissions for a chat
/// there end. The safe direction: no "Really?".
/// </summary>
[NoTool("the approval of a tool call is the person's own step, never a tool (TOOL-04)")]
public sealed class DenyToolCall(AuditStore audit, TimeProvider clock) : Service<ApprovalChoice, None>
{
    public override ServiceInfo Info => new(Op.Write, Permissions.Session);

    protected override async ValueTask<Result<None>> Run(Call<ApprovalChoice> c)
    {
        var (tx, ct, now) = (c.Tx, c.Ct, clock.GetUtcNow());
        if (await ToolProposals.GetAsync(tx, c.UserId, c.In.Id, ct) is not { } p) return ToolErrors.ApprovalMissing;
        if (await ToolProposals.DenyAsync(tx, c.UserId, c.In.Id, now, ct) is null) return ToolErrors.NotOpen;
        if (c.In.Stop && p.ClientId is { } clientId && await ToolStore.ClientOfAsync(tx, c.UserId, clientId, ct) is { } client && client.LevelIn(p.AppId) == ClientLevel.Propose)
        {
            await ToolStore.SetLevelAsync(tx, c.UserId, clientId, p.AppId, ClientLevel.Read, ct);
            await ToolProposals.CancelOpenAsync(tx, clientId, p.AppId, "stopped", now, ct);
            await ChatGrants.EndForClientAsync(tx, clientId, p.AppId, "level", now, ct);
        }
        await audit.AddAsync(tx, c.Caller.Name, "tool.deny", c.Client.Address, $"{p.Id}, {p.AppName}, {p.Tool}{(c.In.Stop ? ", stop" : "")}", ct);
        return new None();
    }
}

using Base.Accounts;
using Base.Core;
using Base.Data;
using Base.Service;
using JulOS.Hub;

namespace JulOS.Tools;

// The person's side of the approvals (moved from the old McpApprovalEndpoints, decisions 22 to 27): the lists, the sheet of one request, Allow (once, for a dangerous one with a fresh proof, for this chat), Deny. Every service names the person (user_id of the row) and
// answers "not there" for another person's row, an administrator's included. The history of security shows names and ids (tool.approve, tool.deny, tool.chat.grant), never a value.

/// <summary>Both lists of the person in ONE batch: the open requests (waiting, approved, used) and the finished ones, and how many permissions for a chat run. No values.</summary>
[NoTool("the approvals of an AI are the person's own to see, never an AI's tool (TOOL-04)")]
public sealed class ReadApprovals(TimeProvider clock) : Service<None, ApprovalList>
{
    public override ServiceInfo Info => new(Op.Read, Permissions.Session);

    protected override async ValueTask<Result<ApprovalList>> Run(Call<None> c)
    {
        var batch = c.Sql.Batch();
        var open = batch.Add(ToolProposals.ListSql(true), ToolProposals.Read, c.UserId, 50);
        var recent = batch.Add(ToolProposals.ListSql(false), ToolProposals.Read, c.UserId, 30);
        var grants = batch.Add(ChatGrants.CountSql, r => r.GetInt32(0), c.UserId, clock.GetUtcNow());
        await batch.RunAsync(c.Ct);
        return new ApprovalList([.. open.Items.Select(p => p.ToApproval())], [.. recent.Items.Select(p => p.ToApproval())], grants.Items[0]);
    }
}

/// <summary>The sheet of one request in ONE batch: the values exactly as they will be sent (only while it waits or is approved), what the app and the agent said, the fingerprint the buttons echo, and whether "for this chat" is offered (a routine request with a chat, whose client may still ask for writes).</summary>
[NoTool("the approvals of an AI are the person's own to see, never an AI's tool (TOOL-04)")]
public sealed class ReadApprovalSheet(ToolProposals proposals) : Service<Guid, ApprovalSheet>
{
    public override ServiceInfo Info => new(Op.Read, Permissions.Session) { Secret = true };

    protected override async ValueTask<Result<ApprovalSheet>> Run(Call<Guid> c)
    {
        var batch = c.Sql.Batch();
        var row = batch.Add($"select {ToolProposals.Columns} from tool_proposals where id = $1 and user_id = $2", ToolProposals.Read, c.In, c.UserId);
        var sealedValues = batch.Add("select args_sealed from tool_proposals where id = $1 and user_id = $2 and state in ('waiting', 'approved') and args_sealed is not null", r => r.GetFieldValue<byte[]>(0), c.In, c.UserId);
        var client = batch.Add("""
            select k.kind, k.active, coalesce((select a.level from tool_client_apps a where a.client_id = k.id and a.app_id = p.app_id), 'none')
            from tool_proposals p join tool_clients k on k.id = p.client_id where p.id = $1 and p.user_id = $2
            """, r => (Kind: r.GetString(0) == "assistant" ? ClientKind.Assistant : ClientKind.Agent, Active: r.GetBoolean(1), Level: ToolStore.Level(r.GetString(2))), c.In, c.UserId);
        await batch.RunAsync(c.Ct);
        if (row.Items.Count == 0) return ToolErrors.ApprovalMissing;
        var p = row.Items[0];
        var (kind, active, level) = client.Items.Count == 1 ? client.Items[0] : (ClientKind.Agent, false, ClientLevel.None);
        var canChat = p.State == "waiting" && active && ToolRules.CanChat(p.Danger, p.Chat, level == ClientLevel.Propose);
        return new ApprovalSheet(p.ToApproval(), p.Fingerprint, sealedValues.Items.Count == 1 ? proposals.Open(sealedValues.Items[0], p.Id) : null, p.Preview, p.Reason, kind, canChat);
    }
}

/// <summary>The checks every Allow shares, in the old order, and the change itself (inside the transaction of the service that calls it).</summary>
internal static class Allowing
{
    public static async ValueTask<Result<ProposalRow>> ApproveAsync(Call<ApprovalChoice> c, string danger, bool forChat, AuditStore audit, TimeProvider clock)
    {
        var (tx, ct, now) = (c.Tx, c.Ct, clock.GetUtcNow());
        if (c.In.Fingerprint is not { Length: 43 }) return ToolErrors.Field("fingerprint", "tool.fingerprint");
        if (await ToolProposals.GetAsync(tx, c.UserId, c.In.Id, ct) is not { } p) return ToolErrors.ApprovalMissing;
        if (p.State != "waiting") return ToolErrors.NotWaiting;
        if (!System.Security.Cryptography.CryptographicOperations.FixedTimeEquals(System.Text.Encoding.UTF8.GetBytes(p.Fingerprint), System.Text.Encoding.UTF8.GetBytes(c.In.Fingerprint))) return ToolErrors.FingerprintChanged;
        // the client must still be there, active, and at level propose for this app: a lowered level or a blocked client ends the request, so a late Allow runs nothing
        if (p.ClientId is not { } clientId || await ToolStore.ClientOfAsync(tx, c.UserId, clientId, ct) is not { Active: true } client) return ToolErrors.ClientInactive;
        if (client.LevelIn(p.AppId) != ClientLevel.Propose) return ToolErrors.LevelChanged;
        // the mark "dangerous" is the AI app's word and not trusted, but it decides which door the person goes through: a dangerous request asks for a fresh proof, a routine one does not
        if (danger == "routine" && p.Danger == "dangerous") return ToolErrors.NeedsProof;
        if (danger == "dangerous" && p.Danger != "dangerous") return ToolErrors.NoProofNeeded;
        if (forChat && !ToolRules.CanChat(p.Danger, p.Chat, true)) return ToolErrors.NoChat;
        if (await ToolProposals.ApproveAsync(tx, c.UserId, c.In.Id, c.In.Fingerprint, p.Danger == "dangerous", now, ct) is not { } approved) return ToolErrors.NotWaiting;
        await audit.AddAsync(tx, c.Caller.Name, "tool.approve", c.Client.Address, $"{approved.Id}, {approved.AppName}, {approved.Tool}{(approved.Stp ? ", second factor" : "")}{(forChat ? ", chat" : "")}", ct);
        return approved;
    }
}

/// <summary>Allow once: a routine request becomes approved for exactly these values, to be used within 5 minutes. A dangerous one is allowed by <see cref="ApproveDangerousToolCall"/>.</summary>
[NoTool("the approval of a tool call is the person's own step, never a tool (TOOL-04)")]
public sealed class ApproveToolCall(AuditStore audit, TimeProvider clock) : Service<ApprovalChoice, Approval>
{
    public override ServiceInfo Info => new(Op.Write, Permissions.Session);

    protected override async ValueTask<Result<Approval>> Run(Call<ApprovalChoice> c)
    {
        var r = await Allowing.ApproveAsync(c, "routine", false, audit, clock);
        return r.Ok ? r.Value.ToApproval() : r.Error!;
    }
}

/// <summary>
/// Allow a dangerous request, once: asks for a fresh second factor (a passkey or a code) that is USED UP by this Allow (AUTH-15, <see cref="ServiceInfo.SpendsProof"/>): the statement then carries <c>stp</c> and the app's own door runs the dangerous tool. A request that is
/// not marked dangerous is refused here (<c>tool.no_proof_needed</c>), so the proof is never spent on a routine one.
/// </summary>
[NoTool("the approval of a tool call is the person's own step, never a tool (TOOL-04)")]
public sealed class ApproveDangerousToolCall(AuditStore audit, TimeProvider clock) : Service<ApprovalChoice, Approval>
{
    public const string Purpose = "tool.approve";

    public override ServiceInfo Info => new(Op.Write, Permissions.Session) { StepUp = Purpose, SpendsProof = true };

    protected override async ValueTask<Result<Approval>> Run(Call<ApprovalChoice> c)
    {
        var r = await Allowing.ApproveAsync(c, "dangerous", false, audit, clock);
        return r.Ok ? r.Value.ToApproval() : r.Error!;
    }
}

/// <summary>
/// "For this chat" (decision 22): allows THIS request once, as Allow does, and gives the person's yes for the whole chat it came from: all normal (not dangerous) tools of this app for this chat of this client, until the chat ends and 24 hours at most. Only a routine request that
/// carries a chat, from a client that may still ask for writes in the app (the sheet offers the button under the same rule). Narrow on purpose: one app, one chat, one client; a dangerous tool is never covered (the base's gate of the app refuses it in the mode chat, and a dangerous request
/// has no such button). The yes is the person's own act: no proof is asked, as for Allow once, because it only widens what a routine write may do for one chat.
/// </summary>
[NoTool("the approval of a tool call is the person's own step, never a tool (TOOL-04)")]
public sealed class ApproveToolCallForChat(AuditStore audit, TimeProvider clock) : Service<ApprovalChoice, Approval>
{
    public override ServiceInfo Info => new(Op.Write, Permissions.Session);

    protected override async ValueTask<Result<Approval>> Run(Call<ApprovalChoice> c)
    {
        var r = await Allowing.ApproveAsync(c, "routine", true, audit, clock);
        if (!r.Ok) return r.Error!;
        var p = r.Value;
        var ends = await ChatGrants.GrantAsync(c.Tx, c.UserId, p.ClientId!.Value, p.AppId, p.Chat!, clock.GetUtcNow(), c.Ct);
        await audit.AddAsync(c.Tx, c.Caller.Name, "tool.chat.grant", c.Client.Address, $"{p.ClientName}, {p.AppName}, until {ends:u}", c.Ct);
        return p.ToApproval();
    }
}

/// <summary>
/// Deny: a waiting or approved (unused) request ends as denied and its values are wiped. With <see cref="ApprovalChoice.Stop"/> the person also stops this client in this app: it goes back to read, its other open requests there are cancelled and its permissions for a chat
/// there end. The safe direction: no proof.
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

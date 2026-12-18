using Base.Accounts;
using Base.Core;
using Base.Data;
using Base.Service;
using JulOS.Hub;

namespace JulOS.Tools;

// What the person lets each client of the AI app do in each app (moved from the old McpApprovalEndpoints: levels and the trust switch). Rights that GROW (a level up, trust) ask "Really?"; rights that SHRINK do not (they only narrow). Lowering a level
// from propose ends what waited or was approved for that client in that app, and its permissions for a chat there (decision 22).

/// <summary>The person's clients with the apps each has a level in, and the apps the person has a role in (to give a level in), in ONE read.</summary>
[NoTool("what an AI client may do is the person's own to see, never an AI's tool (TOOL-04)")]
public sealed class ReadToolClients : Service<None, ClientList>
{
    public override ServiceInfo Info => new(Op.Read, Permissions.Session);

    protected override async ValueTask<Result<ClientList>> Run(Call<None> c)
    {
        var batch = c.Sql.Batch();
        var clients = batch.Add("select id, name, kind, trusted, active, last_used_at, auto from tool_clients where user_id = $1 order by lower(name)",
            r => (Id: r.GetGuid(0), Name: r.GetString(1), Kind: r.GetString(2) == "assistant" ? ClientKind.Assistant : ClientKind.Agent, Trusted: r.GetBoolean(3), Active: r.GetBoolean(4), Last: r.IsDBNull(5) ? (DateTimeOffset?)null : r.Time(5), Auto: r.GetBoolean(6)), c.UserId);
        // every level a client has, by the name of its app: also one in an app that is no target now (so the person can see it and lower it, TOOLS-06)
        var levels = batch.Add("select a.client_id, a.app_id, a.level, o.name from tool_client_apps a join tool_clients k on k.id = a.client_id join oidc_apps o on o.id = a.app_id where k.user_id = $1 order by lower(o.name)",
            r => (Client: r.GetGuid(0), App: r.GetGuid(1), Level: ToolStore.Level(r.GetString(2)), Name: r.GetString(3)), c.UserId);
        var apps = batch.Add($"""
            select g.app_id, g.name from ({ToolStore.TargetsSql}) g
            where $1 = ({IssuerOwner.IdSql}) or exists (select 1 from oidc_roles r where r.app_id = g.app_id and r.user_id = $1)
            order by lower(g.name)
            """, r => (Id: r.GetGuid(0), Name: r.GetString(1)), c.UserId);
        await batch.RunAsync(c.Ct);
        // the apps to choose in the form: those a level can be given in, and those a client has a level in already (to lower it)
        var choices = apps.Items.Select(a => new ClientAppChoice(a.Id, a.Name)).ToList();
        foreach (var l in levels.Items) if (choices.All(x => x.AppId != l.App)) choices.Add(new ClientAppChoice(l.App, l.Name));
        // the level in effect (decision 138): a row says it (an automatic client also shows its explicit none, the person's no); an automatic client has propose in every app it can reach that has no row
        return new ClientList([.. clients.Items.Select(k =>
        {
            var own = levels.Items.Where(l => l.Client == k.Id && (l.Level != ClientLevel.None || k.Auto)).Select(l => new ClientAppLevel(l.App, l.Name, l.Level)).ToList();
            if (k.Auto) own.AddRange(apps.Items.Where(a => levels.Items.All(l => l.Client != k.Id || l.App != a.Id)).Select(a => new ClientAppLevel(a.Id, a.Name, ClientLevel.Propose)));
            return new ClientRow(k.Id, k.Name, k.Kind, k.Trusted, k.Active, k.Last, [.. own.OrderBy(a => a.AppName, StringComparer.CurrentCultureIgnoreCase)], k.Auto);
        })], choices);
    }
}

internal static class Levels
{
    public static ClientLevel? Parse(string? level) => level switch { "none" => ClientLevel.None, "read" => ClientLevel.Read, "propose" => ClientLevel.Propose, _ => null };

    /// <summary>The checks and the change of a level; <paramref name="wider"/> says which direction this service is for.</summary>
    public static async ValueTask<Result<None>> SetAsync(Call<ClientLevelInput> c, bool wider, AuditStore audit, TimeProvider clock)
    {
        var (tx, ct, now) = (c.Tx, c.Ct, clock.GetUtcNow());
        if (Parse(c.In.Level) is not { } level) return ToolErrors.Field("level", "tool.level");
        if (await ToolStore.ClientOfAsync(tx, c.UserId, c.In.ClientId, ct) is not { } client) return ToolErrors.ClientMissing;
        // more rights only in an app the AI app can reach and the person has a role in; LESS is always possible, also in an app that is no target any more (unlinked, off, role gone)
        if (wider && !(await ToolStore.AppsOfAsync(tx, c.UserId, ct)).Any(a => a.Id == c.In.AppId)) return ToolErrors.AppMissing;
        var before = client.LevelIn(c.In.AppId);
        if (wider ? level <= before : level >= before) return wider ? ToolErrors.NotWider : ToolErrors.NotNarrower;
        await ToolStore.SetLevelAsync(tx, c.UserId, c.In.ClientId, c.In.AppId, level, ct);
        // lowering from propose ends what waited or was approved for this client in this app, and its yes for a chat there
        if (before == ClientLevel.Propose && level != ClientLevel.Propose)
        {
            await ToolProposals.CancelOpenAsync(tx, c.In.ClientId, c.In.AppId, "level_lowered", now, ct);
            await ChatGrants.EndForClientAsync(tx, c.In.ClientId, c.In.AppId, "level", now, ct);
        }
        await audit.AddAsync(tx, c.Caller.Name, "tool.client.level", c.Client.Address, $"{client.Name}, {c.In.AppId}, {ToolStore.Word(level)}", ct);
        return new None();
    }
}

/// <summary>Gives a client more rights in an app (none to read or propose, read to propose): the person is asked "Really?" first (AUTH-15). Never for an app the person has no role in.</summary>
[NoTool("what an AI client may do is the person's own decision, never a tool (TOOL-04)")]
public sealed class SetClientLevel(AuditStore audit, TimeProvider clock) : Service<ClientLevelInput, None>
{
    public const string Purpose = "tool.level";

    public override ServiceInfo Info => new(Op.Write, Permissions.Session) { StepUp = Purpose };

    protected override ValueTask<Result<None>> Run(Call<ClientLevelInput> c) => Levels.SetAsync(c, true, audit, clock);
}

/// <summary>Takes rights away (propose to read or none, read to none): at once, no "Really?" (it only narrows).</summary>
[NoTool("what an AI client may do is the person's own decision, never a tool (TOOL-04)")]
public sealed class LowerClientLevel(AuditStore audit, TimeProvider clock) : Service<ClientLevelInput, None>
{
    public override ServiceInfo Info => new(Op.Write, Permissions.Session);

    protected override ValueTask<Result<None>> Run(Call<ClientLevelInput> c) => Levels.SetAsync(c, false, audit, clock);
}

/// <summary>
/// "Allow in all apps" (decision 138): the one tap after which the client works like Claude Code's auto mode in every app the person has a role in: reads and normal changes run, dangerous ones still wait for the person's yes. An explicit level of an app (none, read) wins over it.
/// It gives more rights, so the person is asked "Really?" first (the purpose of a level up, AUTH-15).
/// </summary>
[NoTool("what an AI client may do is the person's own decision, never a tool (TOOL-04)")]
public sealed class SetClientAuto(AuditStore audit) : Service<ClientTrustInput, None>
{
    public override ServiceInfo Info => new(Op.Write, Permissions.Session) { StepUp = SetClientLevel.Purpose };

    protected override async ValueTask<Result<None>> Run(Call<ClientTrustInput> c)
    {
        if (await ToolStore.ClientOfAsync(c.Tx, c.UserId, c.In.ClientId, c.Ct) is not { } client) return ToolErrors.ClientMissing;
        if (client.Auto) return ToolErrors.NotWider;
        await ToolStore.SetAutoAsync(c.Tx, c.UserId, client.Id, true, c.Ct);
        await audit.AddAsync(c.Tx, c.Caller.Name, "tool.client.auto", c.Client.Address, client.Name, c.Ct);
        return new None();
    }
}

/// <summary>
/// "Automatic off": the client keeps only its own rows (an app without a row is none again). It narrows, so no "Really?"; like lowering from propose it ends what waited or was approved for the client and its yes for a chat (every app: the person said stop).
/// </summary>
[NoTool("what an AI client may do is the person's own decision, never a tool (TOOL-04)")]
public sealed class EndClientAuto(AuditStore audit, TimeProvider clock) : Service<ClientTrustInput, None>
{
    public override ServiceInfo Info => new(Op.Write, Permissions.Session);

    protected override async ValueTask<Result<None>> Run(Call<ClientTrustInput> c)
    {
        var now = clock.GetUtcNow();
        if (await ToolStore.ClientOfAsync(c.Tx, c.UserId, c.In.ClientId, c.Ct) is not { } client) return ToolErrors.ClientMissing;
        if (!client.Auto) return ToolErrors.NotNarrower;
        await ToolStore.SetAutoAsync(c.Tx, c.UserId, client.Id, false, c.Ct);
        await ToolProposals.CancelOpenAsync(c.Tx, client.Id, null, "level_lowered", now, c.Ct);
        await ChatGrants.EndForClientAsync(c.Tx, client.Id, null, "level", now, c.Ct);
        await audit.AddAsync(c.Tx, c.Caller.Name, "tool.client.auto_end", c.Client.Address, client.Name, c.Ct);
        return new None();
    }
}

/// <summary>"Trust this agent": a trusted client at level propose may use the app's freed tools without asking. Widens what an outside agent may do: the person is asked "Really?" first.</summary>
[NoTool("what an AI client may do is the person's own decision, never a tool (TOOL-04)")]
public sealed class TrustClient(AuditStore audit) : Service<ClientTrustInput, None>
{
    public const string Purpose = "tool.trust";

    public override ServiceInfo Info => new(Op.Write, Permissions.Session) { StepUp = Purpose };

    protected override async ValueTask<Result<None>> Run(Call<ClientTrustInput> c)
    {
        if (await ToolStore.ClientOfAsync(c.Tx, c.UserId, c.In.ClientId, c.Ct) is not { } client || !await ToolStore.SetTrustedAsync(c.Tx, c.UserId, client.Id, true, c.Ct)) return ToolErrors.ClientMissing;
        await audit.AddAsync(c.Tx, c.Caller.Name, "tool.client.trust", c.Client.Address, client.Name, c.Ct);
        return new None();
    }
}

/// <summary>Takes the trust back: at once, no "Really?"; the next statement is decided from the stored value.</summary>
[NoTool("what an AI client may do is the person's own decision, never a tool (TOOL-04)")]
public sealed class UntrustClient(AuditStore audit) : Service<ClientTrustInput, None>
{
    public override ServiceInfo Info => new(Op.Write, Permissions.Session);

    protected override async ValueTask<Result<None>> Run(Call<ClientTrustInput> c)
    {
        if (await ToolStore.ClientOfAsync(c.Tx, c.UserId, c.In.ClientId, c.Ct) is not { } client || !await ToolStore.SetTrustedAsync(c.Tx, c.UserId, client.Id, false, c.Ct)) return ToolErrors.ClientMissing;
        await audit.AddAsync(c.Tx, c.Caller.Name, "tool.client.untrust", c.Client.Address, client.Name, c.Ct);
        return new None();
    }
}

/// <summary>
/// Stops a client: it is refused with <c>client_blocked</c> from its next call, every open request of it ends and its permissions for a chat end (<c>ended_by</c> client). The safe direction: no "Really?". A stopped client stays in the list until the person deletes it, so the stop is not
/// forgotten (a deleted one that comes back is a new client with no right).
/// </summary>
[NoTool("what an AI client may do is the person's own decision, never a tool (TOOL-04)")]
public sealed class BlockToolClient(AuditStore audit, TimeProvider clock) : Service<ClientTrustInput, None>
{
    public override ServiceInfo Info => new(Op.Write, Permissions.Session);

    protected override async ValueTask<Result<None>> Run(Call<ClientTrustInput> c)
    {
        var now = clock.GetUtcNow();
        if (await ToolStore.ClientOfAsync(c.Tx, c.UserId, c.In.ClientId, c.Ct) is not { } client || !await ToolStore.SetActiveAsync(c.Tx, c.UserId, client.Id, false, c.Ct)) return ToolErrors.ClientMissing;
        await ToolProposals.CancelOpenAsync(c.Tx, client.Id, null, "blocked", now, c.Ct);
        await ChatGrants.EndForClientAsync(c.Tx, client.Id, null, "client", now, c.Ct);
        await audit.AddAsync(c.Tx, c.Caller.Name, "tool.client.block", c.Client.Address, client.Name, c.Ct);
        return new None();
    }
}

/// <summary>Deletes a client with its levels and permissions for a chat; its open requests end. Only takes away: no "Really?". When the AI app reports the same client again it is a new one with no level.</summary>
[NoTool("what an AI client may do is the person's own decision, never a tool (TOOL-04)")]
public sealed class DeleteToolClient(AuditStore audit, TimeProvider clock) : Service<ClientTrustInput, None>
{
    public override ServiceInfo Info => new(Op.Write, Permissions.Session);

    protected override async ValueTask<Result<None>> Run(Call<ClientTrustInput> c)
    {
        if (await ToolStore.ClientOfAsync(c.Tx, c.UserId, c.In.ClientId, c.Ct) is not { } client) return ToolErrors.ClientMissing;
        await ToolProposals.CancelOpenAsync(c.Tx, client.Id, null, "client_deleted", clock.GetUtcNow(), c.Ct);
        if (!await ToolStore.DeleteClientAsync(c.Tx, c.UserId, client.Id, c.Ct)) return ToolErrors.ClientMissing;
        await audit.AddAsync(c.Tx, c.Caller.Name, "tool.client.delete", c.Client.Address, client.Name, c.Ct);
        return new None();
    }
}

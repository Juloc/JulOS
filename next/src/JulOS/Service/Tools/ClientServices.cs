using Base.Accounts;
using Base.Core;
using Base.Data;
using Base.Service;
using JulOS.Hub;

namespace JulOS.Tools;

// What the person lets each client of the AI app do in each app (moved from the old McpApprovalEndpoints: levels and the trust switch). Rights that GROW (a level up, trust) ask for a fresh proof; rights that SHRINK do not (they only narrow). Lowering a level
// from propose ends what waited or was approved for that client in that app, and its permissions for a chat there (decision 22).

/// <summary>The person's clients with the apps each has a level in, and the apps the person has a role in (to give a level in), in ONE read.</summary>
[NoTool("what an AI client may do is the person's own to see, never an AI's tool (TOOL-04)")]
public sealed class ReadToolClients : Service<None, ClientList>
{
    public override ServiceInfo Info => new(Op.Read, Permissions.Session);

    protected override async ValueTask<Result<ClientList>> Run(Call<None> c)
    {
        var batch = c.Sql.Batch();
        var clients = batch.Add("select id, name, kind, trusted, active, last_used_at from tool_clients where user_id = $1 order by lower(name)",
            r => (Id: r.GetGuid(0), Name: r.GetString(1), Kind: r.GetString(2) == "assistant" ? ClientKind.Assistant : ClientKind.Agent, Trusted: r.GetBoolean(3), Active: r.GetBoolean(4), Last: r.IsDBNull(5) ? (DateTimeOffset?)null : r.Time(5)), c.UserId);
        var levels = batch.Add("select a.client_id, a.app_id, a.level from tool_client_apps a join tool_clients k on k.id = a.client_id where k.user_id = $1", r => (Client: r.GetGuid(0), App: r.GetGuid(1), Level: ToolStore.Level(r.GetString(2))), c.UserId);
        var apps = batch.Add($"""
            select a.id, a.name from tool_apps t join oidc_apps a on a.id = t.app_id and a.enabled
            where $1 = ({IssuerOwner.IdSql}) or exists (select 1 from oidc_roles r where r.app_id = a.id and r.user_id = $1)
            order by lower(a.name)
            """, r => (Id: r.GetGuid(0), Name: r.GetString(1)), c.UserId);
        await batch.RunAsync(c.Ct);
        return new ClientList([.. clients.Items.Select(k => new ClientRow(k.Id, k.Name, k.Kind, k.Trusted, k.Active, k.Last,
            [.. apps.Items.Select(a => new ClientAppLevel(a.Id, a.Name, levels.Items.Where(l => l.Client == k.Id && l.App == a.Id).Select(l => l.Level).FirstOrDefault())).Where(a => a.Level != ClientLevel.None)]))],
            [.. apps.Items.Select(a => new ClientAppChoice(a.Id, a.Name))]);
    }
}

internal static class Levels
{
    public static string Word(ClientLevel level) => level switch { ClientLevel.Propose => "propose", ClientLevel.Read => "read", _ => "none" };

    public static ClientLevel? Parse(string? level) => level switch { "none" => ClientLevel.None, "read" => ClientLevel.Read, "propose" => ClientLevel.Propose, _ => null };

    /// <summary>The checks and the change of a level; <paramref name="wider"/> says which direction this service is for.</summary>
    public static async ValueTask<Result<None>> SetAsync(Call<ClientLevelInput> c, bool wider, AuditStore audit, TimeProvider clock)
    {
        var (tx, ct, now) = (c.Tx, c.Ct, clock.GetUtcNow());
        if (Parse(c.In.Level) is not { } level) return ToolErrors.Field("level", "tool.level");
        if (await ToolStore.ClientOfAsync(tx, c.UserId, c.In.ClientId, ct) is not { } client) return ToolErrors.ClientMissing;
        if (!(await ToolStore.AppsOfAsync(tx, c.UserId, ct)).Any(a => a.Id == c.In.AppId)) return ToolErrors.AppMissing;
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

/// <summary>Gives a client more rights in an app (none to read or propose, read to propose): the person confirms who they are first (AUTH-15). Never for an app the person has no role in.</summary>
[NoTool("what an AI client may do is the person's own decision, never a tool (TOOL-04)")]
public sealed class SetClientLevel(AuditStore audit, TimeProvider clock) : Service<ClientLevelInput, None>
{
    public const string Purpose = "tool.level";

    public override ServiceInfo Info => new(Op.Write, Permissions.Session) { StepUp = Purpose };

    protected override ValueTask<Result<None>> Run(Call<ClientLevelInput> c) => Levels.SetAsync(c, true, audit, clock);
}

/// <summary>Takes rights away (propose to read or none, read to none): at once, no proof (it only narrows).</summary>
[NoTool("what an AI client may do is the person's own decision, never a tool (TOOL-04)")]
public sealed class LowerClientLevel(AuditStore audit, TimeProvider clock) : Service<ClientLevelInput, None>
{
    public override ServiceInfo Info => new(Op.Write, Permissions.Session);

    protected override ValueTask<Result<None>> Run(Call<ClientLevelInput> c) => Levels.SetAsync(c, false, audit, clock);
}

/// <summary>"Trust this agent": a trusted client at level propose may use the app's freed tools without asking. Widens what an outside agent may do: the person confirms who they are first.</summary>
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

/// <summary>Takes the trust back: at once, no proof; the next statement is decided from the stored value.</summary>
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

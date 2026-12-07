using Base.Accounts;
using Base.Core;
using Base.Data;
using Base.Service;
using JulOS.Hub;
using Npgsql;

namespace JulOS.Tools;

// What the owner of the centre sets so the AI app's tool calls can be signed (decisions 22 to 27, as the administration of the centre: the owner alone, with a step-up): which app is THE AI app, and for every registered app the address statements are for and the id the app
// has itself. Until the app links of step 4 exist, this is what an app link would say.

/// <summary>The setup in ONE batch: the address of the AI app, and every registered app with what is set for it (the owner only, as every page of the centre).</summary>
[NoTool("the administration of the sign-in centre is not a tool (TOOL-04)")]
public sealed class ReadToolSetup : Service<None, ToolSetup>
{
    public override ServiceInfo Info => new(Op.Read, HubPermissions.Centre, Area.Admin);

    protected override async ValueTask<Result<ToolSetup>> Run(Call<None> c)
    {
        var batch = c.Sql.Batch();
        var people = batch.Add(AppRegistry.PeopleSql, AppRegistry.ReadPerson);
        var ai = batch.Add("select value #>> '{}' from instance_settings where key = $1", r => r.GetString(0), ToolSettings.AiKey);
        var apps = batch.Add("select a.id, a.name, t.origin, t.tool_app, a.redirect_uris[1] from oidc_apps a left join tool_apps t on t.app_id = a.id order by lower(a.name)",
            r => new ToolSetupApp(r.GetGuid(0), r.GetString(1), r.TextOrNull(2), r.TextOrNull(3), ToolRules.OriginOf(r.TextOrNull(4)) ?? ""));
        await batch.RunAsync(c.Ct);
        if (!people.Items.Any(p => p.Owner && p.Id == c.UserId)) return CentreErrors.OwnerOnly;
        return new ToolSetup(ai.Items.Count == 1 ? ToolRules.OriginOf(ai.Items[0]) : null, apps.Items);
    }
}

/// <summary>Sets or clears the address of the AI app (the setting <see cref="ToolSettings.AiKey"/>): only the connect key of the app at this address opens the door of the statements. A dangerous step (AUTH-15), the owner alone. History: <c>tool.ai.set</c> or <c>tool.ai.reset</c>.</summary>
[NoTool("the administration of the sign-in centre is not a tool (TOOL-04)")]
public sealed class SetToolAiOrigin(AuditStore audit) : Service<AiOriginInput, None>
{
    public const string Purpose = "tool.ai";

    public override ServiceInfo Info => new(Op.Write, HubPermissions.Centre, Area.Admin) { StepUp = Purpose };

    protected override Error? Validate(AiOriginInput input) =>
        string.IsNullOrWhiteSpace(input.Origin) || ToolRules.OriginOf(input.Origin) is not null ? null : ToolErrors.Field("origin", "tool.origin");

    protected override async ValueTask<Result<None>> Run(Call<AiOriginInput> c)
    {
        if (!await AppRegistry.IsOwnerAsync(c.Tx, c.UserId, c.Ct)) return CentreErrors.OwnerOnly;
        if (string.IsNullOrWhiteSpace(c.In.Origin))
        {
            await c.Tx.ExecAsync("delete from instance_settings where key = $1", c.Ct, ToolSettings.AiKey);
            await audit.AddAsync(c.Tx, c.Caller.Name, "tool.ai.reset", c.Client.Address, null, c.Ct);
            return new None();
        }
        var origin = ToolRules.OriginOf(c.In.Origin)!;
        await c.Tx.ExecAsync("insert into instance_settings (key, value) values ($1, to_jsonb($2::text)) on conflict (key) do update set value = excluded.value, updated_at = now()", c.Ct, ToolSettings.AiKey, origin);
        await audit.AddAsync(c.Tx, c.Caller.Name, "tool.ai.set", c.Client.Address, origin, c.Ct);
        return new None();
    }
}

/// <summary>
/// Makes a registered app reachable for the AI app's tools: the address the statements are for (<c>aud</c>, the app's own address as it connected to the AI app) and the id the app has itself (<c>BaseAppOptions.Id</c>, the claim <c>app</c> of a chat statement).
/// Both empty takes it away (the app's tools are then out of reach; the clients' levels stay, and are of no use). A dangerous step (AUTH-15), the owner alone. History: <c>tool.app.set</c> or <c>tool.app.reset</c>.
/// </summary>
[NoTool("the administration of the sign-in centre is not a tool (TOOL-04)")]
public sealed class SetToolApp(AuditStore audit) : Service<ToolAppInput, None>
{
    public const string Purpose = "tool.app";

    public override ServiceInfo Info => new(Op.Write, HubPermissions.Centre, Area.Admin) { StepUp = Purpose };

    private static bool Empty(ToolAppInput i) => string.IsNullOrWhiteSpace(i.Origin) && string.IsNullOrWhiteSpace(i.ToolApp);

    protected override Error? Validate(ToolAppInput input)
    {
        if (Empty(input)) return null;
        var v = new Validator();
        if (ToolRules.OriginOf(input.Origin) is null) v.Fail("origin", "tool.origin");
        if (!System.Text.RegularExpressions.Regex.IsMatch(input.ToolApp?.Trim() ?? "", "^[a-z0-9][a-z0-9_-]{0,63}$")) v.Fail("tool_app", "tool.app_id");
        return v.Error;
    }

    protected override async ValueTask<Result<None>> Run(Call<ToolAppInput> c)
    {
        if (!await AppRegistry.IsOwnerAsync(c.Tx, c.UserId, c.Ct)) return CentreErrors.OwnerOnly;
        var names = await c.Tx.QueryAsync("select name from oidc_apps where id = $1", r => r.GetString(0), c.Ct, c.In.AppId);
        if (names.Count == 0) return CentreErrors.AppMissing;
        if (Empty(c.In))
        {
            await c.Tx.ExecAsync("delete from tool_apps where app_id = $1", c.Ct, c.In.AppId);
            await audit.AddAsync(c.Tx, c.Caller.Name, "tool.app.reset", c.Client.Address, names[0], c.Ct);
            return new None();
        }
        var origin = ToolRules.OriginOf(c.In.Origin)!;
        try
        {
            await c.Tx.ExecAsync("insert into tool_apps (app_id, origin, tool_app) values ($1, $2, $3) on conflict (app_id) do update set origin = excluded.origin, tool_app = excluded.tool_app", c.Ct, c.In.AppId, origin, c.In.ToolApp!.Trim());
        }
        catch (PostgresException e) when (e.SqlState == PostgresErrorCodes.UniqueViolation) { return Error.Conflict("tool.origin_taken", "Another app has this address."); }
        await audit.AddAsync(c.Tx, c.Caller.Name, "tool.app.set", c.Client.Address, $"{names[0]}, {origin}, {c.In.ToolApp!.Trim()}", c.Ct);
        return new None();
    }
}

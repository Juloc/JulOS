using Base.Accounts;
using Base.Core;
using Base.Data;
using Base.Service;
using JulOS.Hub;

namespace JulOS.Tools;

// What the owner of the centre sets so the AI app's tool calls can be signed (decisions 22 to 27, as the administration of the centre: the owner alone, with "Really?" (AUTH-15)): which app is THE AI app. The address statements are for and the id an app has itself
// come from the app's live link (decision 32); the owner writes neither (decision 106).

/// <summary>The setup in ONE batch: the address of the AI app, and every registered app with what is set for it (the owner only, as every page of the centre).</summary>
[NoTool("the administration of the sign-in centre is not a tool (TOOL-04)")]
public sealed class ReadToolSetup(JulOS.Desktop.DeskMemory desk) : Service<None, ToolSetup>
{
    public override ServiceInfo Info => new(Op.Read, HubPermissions.Centre, Area.Admin);

    protected override async ValueTask<Result<ToolSetup>> Run(Call<None> c)
    {
        var batch = c.Sql.Batch();
        var people = batch.Add(AppRegistry.PeopleSql, AppRegistry.ReadPerson);
        var ai = batch.Add("select value #>> '{}' from instance_settings where key = $1", r => r.GetString(0), ToolSettings.AiKey);
        // an enabled app with a live link with the right `tools` is reachable; the others are listed too, not linked
        var apps = batch.Add($"select a.id, a.name, g.origin, g.tool_app from oidc_apps a left join ({ToolStore.TargetsSql}) g on g.app_id = a.id order by lower(a.name)",
            r => new ToolSetupApp(r.GetGuid(0), r.GetString(1), r.TextOrNull(2), r.TextOrNull(3)));
        await batch.RunAsync(c.Ct);
        if (!people.Items.Any(p => p.Owner && p.Id == c.UserId)) return CentreErrors.OwnerOnly;
        return new ToolSetup(ai.Items.Count == 1 ? ToolRules.OriginOf(ai.Items[0]) : null, [.. apps.Items.Select(a => a with { Name = desk.NameOf(a.AppId, a.Name, c.Caller) })]);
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

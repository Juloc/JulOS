using Base.Accounts;
using Base.Core;
using Base.Data;
using Base.Service;
using JulOS.Hub;
using JulOS.Tools;

namespace JulOS.Store;

/// <summary>The settings page's read: the two settings as they are stored. The owner alone.</summary>
[NoTool("the store is the administration of the owner, not a tool (TOOL-04)")]
public sealed class ReadStoreSettings : Service<None, StoreSettingsInput>
{
    public override ServiceInfo Info => new(Op.Read, HubPermissions.Centre, Area.Admin);

    protected override async ValueTask<Result<StoreSettingsInput>> Run(Call<None> c)
    {
        var (owner, config) = await StoreErrors.OwnerAndConfigAsync(c.Sql, c.UserId, c.Ct);
        return owner ? new StoreSettingsInput(config.DockerOrigin, config.HubInner, config.DefaultAccess) : CentreErrors.OwnerOnly;
    }
}

/// <summary>
/// Sets or clears the address of the docker app and the inner address of JulOS for installed apps (the settings <see cref="StoreSettings.DockerKey"/> and <see cref="StoreSettings.InnerKey"/>): an empty field clears it. The connection to the docker app itself (its key, with the
/// scope <c>install</c>) is the base's connect page <c>/settings/connect</c>; this only says which connected app is the docker app. A dangerous step (AUTH-15), the owner alone. History: <c>store.settings</c> with the two addresses.
/// </summary>
[NoTool("the store is the administration of the owner, not a tool (TOOL-04)")]
public sealed class SetStoreSettings(AuditStore audit) : Service<StoreSettingsInput, None>
{
    public const string Purpose = "store.settings";

    public override ServiceInfo Info => new(Op.Write, HubPermissions.Centre, Area.Admin) { StepUp = Purpose };

    private static bool Bad(string? text) => !string.IsNullOrWhiteSpace(text) && ToolRules.OriginOf(text) is null;

    protected override Error? Validate(StoreSettingsInput input)
    {
        var v = new Validator();
        if (Bad(input.DockerOrigin)) v.Fail("docker_origin", "store.origin");
        if (Bad(input.HubInner)) v.Fail("hub_inner", "store.origin");
        if (input.DefaultAccess is not null and not (StoreAccess.Home or StoreAccess.Protected)) v.Fail("default_access", "store.access");
        return v.Error;
    }

    protected override async ValueTask<Result<None>> Run(Call<StoreSettingsInput> c)
    {
        if (!await AppRegistry.IsOwnerAsync(c.Tx, c.UserId, c.Ct)) return CentreErrors.OwnerOnly;
        string? docker = null, inner = null;
        foreach (var (key, text) in new[] { (StoreSettings.DockerKey, c.In.DockerOrigin), (StoreSettings.InnerKey, c.In.HubInner) })
        {
            var origin = string.IsNullOrWhiteSpace(text) ? null : ToolRules.OriginOf(text);
            if (key == StoreSettings.DockerKey) docker = origin; else inner = origin;
            if (origin is null) await c.Tx.ExecAsync("delete from instance_settings where key = $1", c.Ct, key);
            else await c.Tx.ExecAsync("insert into instance_settings (key, value) values ($1, to_jsonb($2::text)) on conflict (key) do update set value = excluded.value, updated_at = now()", c.Ct, key, origin);
        }
        if (c.In.DefaultAccess is { } access)          // a form that does not ask leaves the default as it is
            await c.Tx.ExecAsync("insert into instance_settings (key, value) values ($1, to_jsonb($2::text)) on conflict (key) do update set value = excluded.value, updated_at = now()", c.Ct, StoreSettings.AccessKey, access);
        await audit.AddAsync(c.Tx, c.Caller.Name, "store.settings", c.Client.Address, $"docker app: {docker ?? "-"}, inner address: {inner ?? "-"}{(c.In.DefaultAccess is { } chosen ? ", default reach: " + chosen : "")}", c.Ct);
        return new None();
    }
}

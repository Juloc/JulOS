using Base.Accounts;
using Base.Core;
using Base.Data;
using Base.Service;
using JulOS.Hub;

namespace JulOS.Store;

/// <summary>
/// The owner takes an app of the store away (decision 39): the docker app is asked to uninstall it (<c>POST /uninstalls</c>) and a row of the job is kept. The link is taken back only when the job has SUCCEEDED, by the poll in the transaction that records the outcome
/// (<see cref="StoreStore.RevokeLinksAsync"/>, SD-06; the hook of the link blocks its sign-in client, ends its sessions and the yes for its chats and removes its entry at the AI app, as every end of a link does); a failed or timed-out uninstall keeps the link. Refused for a system app before the docker app is asked (decision 94; the docker app's own refusal <c>system_app</c> is the second lock, same code). The link is found by the address of the last install here, when the link at that address is this app's own (or gave no id), or, for an app the store did not install, by the id the app gave when it linked; the link of another app at that address stays. A
/// dangerous step (AUTH-15, decision 762: asks "Really?"). History: <c>store.uninstall</c>. The owner alone. Gives the id of the row.
/// </summary>
[NoTool("the store is the administration of the owner, not a tool (TOOL-04)")]
public sealed class UninstallApp(AuditStore audit, TimeProvider clock, DockerAppClient docker) : Service<AppInput, Guid>
{
    public const string Purpose = "store.uninstall";

    public override ServiceInfo Info => new(Op.Write, HubPermissions.Centre, Area.Admin) { StepUp = Purpose };

    protected override Error? Validate(AppInput input) => StoreRules.AppOk(input.App) ? null : StoreErrors.NotThere;

    protected override ValueTask<Result<Guid>> Run(Call<AppInput> c) => Perform(c, audit, clock, docker, deleteData: false);

    /// <summary>The one uninstall of both services: <paramref name="deleteData"/> false sends the app and nothing else (the data stays); true adds <c>deleteData: true</c> (the docker app removes the volumes after a copy kept 7 days, and the database).</summary>
    internal static async ValueTask<Result<Guid>> Perform(Call<AppInput> c, AuditStore audit, TimeProvider clock, DockerAppClient docker, bool deleteData)
    {
        if (!await AppRegistry.IsOwnerAsync(c.Tx, c.UserId, c.Ct)) return CentreErrors.OwnerOnly;
        if (StoreRules.IsSystem(c.In.App, null)) return StoreErrors.SystemApp;
        if (await StoreStore.RunningAsync(c.Tx, c.In.App, c.Ct)) return StoreErrors.Busy;
        var origin = await StoreStore.LastOriginAsync(c.Tx, c.In.App, c.Ct);
        try
        {
            // the docker app first (SD-01); the link is NOT touched here (SD-06): the poll takes it back when the job has succeeded
            var config = StoreSettings.Parse(await c.Tx.QueryAsync(StoreSettings.ConfigSql, StoreSettings.ReadRow, c.Ct));
            var job = await (await docker.OpenAsync(config, c.Ct)).UninstallAsync(c.In.App, deleteData, c.Ct);
            var label = (await c.Tx.QueryAsync("select label from store_installs where app = $1 order by started_at desc limit 1", r => r.GetString(0), c.Ct, c.In.App)).FirstOrDefault() ?? c.In.App;
            var id = Ids.New();
            await StoreStore.AddAsync(c.Tx, id, "uninstall", c.In.App, label, null, origin, null, false, job, c.UserId, clock.GetUtcNow(), c.Ct);
            await audit.AddAsync(c.Tx, c.Caller.Name, deleteData ? "store.uninstall_data" : "store.uninstall", c.Client.Address, $"{label}{(origin is null ? "" : " (" + origin + ")")}, " + (deleteData ? "data deleted after a copy" : "link kept until the job has succeeded"), c.Ct);
            return id;
        }
        catch (DockerAppException e) { return StoreErrors.From(e); }
    }
}

/// <summary>
/// "Uninstall and delete data" (the owner's yes of 19 December): the same as <see cref="UninstallApp"/> but the docker app is sent <c>deleteData: true</c>: the app's volumes go after a copy (kept 7 days like every copy) and its database goes. A separate step with its own question on the app's page, never on a tile; a system app is refused as for an uninstall. A dangerous step (AUTH-15). History: <c>store.uninstall_data</c>. The owner alone. Gives the id of the row.
/// </summary>
[NoTool("the store is the administration of the owner, not a tool (TOOL-04)")]
public sealed class UninstallAppAndData(AuditStore audit, TimeProvider clock, DockerAppClient docker) : Service<AppInput, Guid>
{
    public const string Purpose = "store.uninstall_data";

    public override ServiceInfo Info => new(Op.Write, HubPermissions.Centre, Area.Admin) { StepUp = Purpose };

    protected override Error? Validate(AppInput input) => StoreRules.AppOk(input.App) ? null : StoreErrors.NotThere;

    protected override ValueTask<Result<Guid>> Run(Call<AppInput> c) => UninstallApp.Perform(c, audit, clock, docker, deleteData: true);
}

/// <summary>
/// The owner has the docker app roll out the next version of an installed app (decision 39, <c>replace: true</c>): its stack, database and volumes stay, the address is renewed with the same host. The app stays linked (no code is made: the docker app refuses a link with a
/// reinstall). A row of the job is kept; the address and the settings of the app come from the last install of the store, when there is one. A dangerous step (AUTH-15). History: <c>store.reinstall</c>. The owner alone. Gives the id of the row.
/// </summary>
[NoTool("the store is the administration of the owner, not a tool (TOOL-04)")]
public sealed class Reinstall(AuditStore audit, TimeProvider clock, DockerAppClient docker) : Service<AppInput, Guid>
{
    public const string Purpose = "store.reinstall";

    public override ServiceInfo Info => new(Op.Write, HubPermissions.Centre, Area.Admin) { StepUp = Purpose };

    protected override Error? Validate(AppInput input) => StoreRules.AppOk(input.App) ? null : StoreErrors.NotThere;

    protected override async ValueTask<Result<Guid>> Run(Call<AppInput> c)
    {
        if (!await AppRegistry.IsOwnerAsync(c.Tx, c.UserId, c.Ct)) return CentreErrors.OwnerOnly;
        if (StoreRules.IsSystem(c.In.App, null)) return StoreErrors.SystemApp;
        if (await StoreStore.RunningAsync(c.Tx, c.In.App, c.Ct)) return StoreErrors.Busy;
        var last = (await c.Tx.QueryAsync("select label, host, origin, reach, protected from store_installs where app = $1 and kind in ('install', 'connect') order by started_at desc limit 1",
            r => (Label: r.GetString(0), Host: r.TextOrNull(1), Origin: r.TextOrNull(2), Reach: r.TextOrNull(3), Protected: r.GetBoolean(4)), c.Ct, c.In.App)).Cast<(string Label, string? Host, string? Origin, string? Reach, bool Protected)?>().FirstOrDefault();
        try
        {
            var config = StoreSettings.Parse(await c.Tx.QueryAsync(StoreSettings.ConfigSql, StoreSettings.ReadRow, c.Ct));
            var job = await (await docker.OpenAsync(config, c.Ct)).StartAsync(new DockerStart(c.In.App, null, null, null, null, true), c.Ct);
            var id = Ids.New();
            var label = last?.Label ?? c.In.App;
            await StoreStore.AddAsync(c.Tx, id, "reinstall", c.In.App, label, last?.Host, last?.Origin, last?.Reach, last?.Protected ?? false, job, c.UserId, clock.GetUtcNow(), c.Ct);
            await audit.AddAsync(c.Tx, c.Caller.Name, "store.reinstall", c.Client.Address, label, c.Ct);
            return id;
        }
        catch (DockerAppException e) { return StoreErrors.From(e); }
    }
}

using Base.Accounts;
using Base.Core;
using Base.Data;
using Base.Service;
using JulOS.Hub;
using JulOS.Links;
using JulOS.Tools;

namespace JulOS.Store;

/// <summary>
/// The owner's one click on an install (docs/ON-BASE.md step 4, S4, decisions 37 to 40): JulOS makes the install code of S3 for <c>https://&lt;host&gt;</c> (installed by the store: <c>by_store</c>), sends the docker app <c>POST /installs</c> with the address, how the app is reached and the
/// link to the hub (<c>hubLink {hub, code, hubInner?}</c>, the inner address from the setting <see cref="StoreSettings.InnerKey"/>), and keeps a row of the job (<see cref="StoreStore"/>); the docker app does the work and shows the progress. Everything is ONE transaction: when the docker app
/// refuses or does not answer, the code is never made and no row is left. A live link of this address is replaced only when the store made it (a code that says so); one made on the consent page or by the owner's own code is not touched. A dangerous step (AUTH-15, decision 762): "Really?" is asked
/// on the same page and the press runs it. The history gets <c>store.install</c> with the app, the address and how it is reached: never the code. The owner of the centre alone. Gives the id of the row.
/// </summary>
[NoTool("the store is the administration of the owner, not a tool (TOOL-04)")]
public sealed class InstallApp(AuditStore audit, TimeProvider clock, ConnectStore connect, ToolSettings tools, IAiEntries ai, DockerAppClient docker) : Service<InstallInput, Guid>
{
    public const string Purpose = "store.install";

    public override ServiceInfo Info => new(Op.Write, HubPermissions.Centre, Area.Admin) { StepUp = Purpose };

    protected override Error? Validate(InstallInput input)
    {
        var v = new Validator();
        if (!StoreRules.AppOk(input.App)) v.Fail("app", "store.app");
        if (!StoreRules.HostOk(input.Host)) v.Fail("host", "store.host");
        if (!StoreRules.ReachOk(input.Reach)) v.Fail("reach", "store.reach");
        if (input.Protected && input.Reach != StoreRules.Internet) v.Fail("protected", "store.protected");
        return v.Error;
    }

    protected override async ValueTask<Result<Guid>> Run(Call<InstallInput> c)
    {
        if (!await AppRegistry.IsOwnerAsync(c.Tx, c.UserId, c.Ct)) return CentreErrors.OwnerOnly;
        var config = StoreSettings.Parse(await c.Tx.QueryAsync(StoreSettings.ConfigSql, StoreSettings.ReadRow, c.Ct));
        var centre = config.Issuer;
        if (centre is null || ConnectRules.OriginOf(centre) is not { } hub) return LinkErrors.CentreOff;
        var origin = StoreRules.OriginOf(c.In.Host!);
        var site = (await c.Tx.QueryAsync("select value #>> '{}' from instance_settings where key = 'site.address'", r => r.GetString(0), c.Ct)).FirstOrDefault();
        // JulOS, the AI app, this installation and the docker app itself are never "installed" (an install code for the docker app's own address would link something else in its place)
        // the install of the AI app itself may sit at the address that is the AI app's already (decision 113: a second install of it); every other app may not
        if (LinkRules.OwnOrigin(origin, centre, await tools.AiOriginAsync(c.Ct), site, StoreRules.IsAiApp(c.In.App)) || string.Equals(config.DockerOrigin, origin, StringComparison.OrdinalIgnoreCase)) return StoreErrors.Field("host", "link.own");
        if (await StoreStore.RunningAsync(c.Tx, c.In.App, c.Ct)) return StoreErrors.Busy;

        // an address that is linked already is not taken over by accident: a link the store made is replaced (by a code that says so); any other is taken back only when the owner ticked the box (the same take-back as Settings > Connected apps, in this transaction, audited the same)
        var live = await c.Tx.QueryAsync("""
            select a.id, a.name, coalesce(l.by_store, false) from connected_apps a left join app_links l on l.connected_app_id = a.id
            where lower(a.origin) = lower($1) and a.key_hash is not null and a.revoked_at is null
            """, r => (Id: r.GetGuid(0), Name: r.GetString(1), ByStore: r.GetBoolean(2)), c.Ct, origin);
        var replace = live.Count > 0;
        if (live.Count > 0 && !live[0].ByStore)
        {
            // the name of the linked app travels in the message, the page names it beside the box
            if (!c.In.ReplaceLink) return new Error(ErrorKind.Invalid, "invalid", live[0].Name, new Dictionary<string, string> { ["replace_link"] = "store.link_exists" });
            if (await connect.RevokeByIdAsync(c.Tx, live[0].Id, c.Ct) is not { } old) return LinkErrors.AlreadyLinked;
            await audit.AddAsync(c.Tx, c.Caller.Name, "connect.revoke", c.Client.Address, $"{old.Name} ({old.Origin}), by the store install", c.Ct);
            await connect.NotifyChangedAsync(c.Tx, old, old.Scopes, [], c.Ct);
            replace = false;
        }

        try
        {
            var session = await docker.OpenAsync(config, c.Ct);
            var catalog = await session.AppsAsync(c.Ct);
            if (catalog.Apps.FirstOrDefault(a => a.Id == c.In.App) is not { } entry) return StoreErrors.From(new DockerAppException("not_found"));
            var name = ConnectRules.NameProblem(entry.Label) is null ? entry.Label : entry.Id;
            var request = LinkRules.CleanInstall(StoreRules.CodeFor(entry.Id, name, origin, await ai.BaseAsync(c.Ct) is not null), new Validator(), byStore: true) with { Replace = replace };
            var code = LinkRules.NewCode();
            if (!await InstallCodes.IssueAsync(c.Tx, LinkRules.Hash(code), request, null, c.UserId, clock.GetUtcNow(), c.Ct, byStore: true)) return LinkErrors.TooMany;

            var job = await session.StartAsync(new DockerStart(entry.Id, c.In.Host, c.In.Reach, c.In.Protected, new DockerHubLink(hub, code, config.HubInner), false), c.Ct);
            var id = Ids.New();
            await StoreStore.AddAsync(c.Tx, id, "install", entry.Id, name, c.In.Host, origin, c.In.Reach, c.In.Protected, job, c.UserId, clock.GetUtcNow(), c.Ct);
            await audit.AddAsync(c.Tx, c.Caller.Name, "store.install", c.Client.Address, $"{name} ({origin}) reach={c.In.Reach}{(c.In.Protected ? " protected" : "")}", c.Ct);
            return id;
        }
        catch (DockerAppException e) { return StoreErrors.From(e); }
    }
}

using Base.Core;
using Base.Service;
using JulOS.Hub;
using JulOS.Tools;

namespace JulOS.Store;

/// <summary>
/// The store's page: the settings, whether the docker app answers and, when it does, its catalog with what JulOS knows of each app (its last install, whether it is linked now), and the installs of the last days. The docker app is asked once (<c>GET /apps</c>); when it does not
/// answer the page says why with a code and still shows the installs. The owner of the centre alone, a step like every page of the administration (decision 18).
/// </summary>
[NoTool("the store is the administration of the owner, not a tool (TOOL-04)")]
public sealed class ReadStore(DockerAppClient docker) : Service<None, StoreView>
{
    public override ServiceInfo Info => new(Op.Read, HubPermissions.Centre, Area.Admin);

    protected override async ValueTask<Result<StoreView>> Run(Call<None> c)
    {
        var batch = c.Sql.Batch();
        var owner = batch.Add(StoreErrors.IsOwnerSql, r => r.GetBoolean(0), c.UserId);
        var latest = batch.Add($"select id, app, state, kind, linked from ({StoreStore.LatestSql}) x", r => new Latest(r.GetGuid(0), r.GetString(1), r.GetString(2), r.GetString(3), r.GetBoolean(4)));
        var live = batch.Add(StoreStore.LiveLinksSql, r => (App: r.GetString(0), Origin: r.GetString(1)));
        var opens = batch.Add(StoreStore.OpenSql, r => (App: r.GetString(0), Origin: r.GetString(1)));
        var recent = batch.Add(StoreStore.RecentSql, StoreStore.Read);
        var config = batch.Add(StoreSettings.ConfigSql, StoreSettings.ReadRow);
        await batch.RunAsync(c.Ct);
        if (!owner.Items.Single()) return CentreErrors.OwnerOnly;

        var settings = StoreSettings.Parse(config.Items);
        string? problem = null, state = null;
        bool caddy = false, database = false;
        IReadOnlyList<StoreApp> apps = [];
        try
        {
            var catalog = await (await docker.OpenAsync(settings, c.Ct)).AppsAsync(c.Ct);
            (state, caddy, database) = (catalog.State, catalog.CaddyConnected, catalog.DatabaseConfigured);
            apps = [.. catalog.Apps.Select(a =>
            {
                var last = latest.Items.FirstOrDefault(l => l.App == a.Id);
                // "linked" is a live link: the one at the address of the newest row of the store (only an uninstall that ran after the install took the app away; a reinstall keeps the link) or one that names this app by its id (an app the store did not install)
                var byId = live.Items.FirstOrDefault(l => l.App == a.Id);
                var linked = last is not null && last.Kind != "uninstall" && last.Linked || a.Installed && byId.Origin is not null;
                return new StoreApp(a.Id, a.Label, a.Version, a.Installed, linked, a.Reach, a.Protected, a.ExceptionCount, a.Blocked, a.Database, last?.Id, last?.State, StoreRules.IsSystem(a.Id, a.System), a.Summary, a.Symbol,
                    // the address to open: only for an app that is installed and was not taken away after, from the store's own install row (http or https only)
                    a.Installed && last is not null && last.Kind != "uninstall" && opens.Items.FirstOrDefault(o => o.App == a.Id) is { } open ? ToolRules.OriginOf(open.Origin) : null, a.Leftover && !a.Installed, a.HubScopes);
            })];
        }
        catch (DockerAppException e) { problem = e.Code; }
        return new StoreView(settings.DockerOrigin, settings.HubInner, problem, state, caddy, database, apps, recent.Items);
    }
}

/// <summary>The newest row of an app of the store's installs, with whether its origin is linked now.</summary>
internal sealed record Latest(Guid Id, string App, string State, string Kind, bool Linked);

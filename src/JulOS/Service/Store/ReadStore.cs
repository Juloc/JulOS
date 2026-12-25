using Base.Core;
using Base.Data;
using Base.Service;
using JulOS.Hub;
using JulOS.Tools;

namespace JulOS.Store;

/// <summary>
/// The store's page: the settings, whether the docker app answers and, when it does, its catalog with what JulOS knows of each app (its last install, whether it is linked now), and the installs of the last days. The docker app is asked once (<c>GET /apps</c>); when it does not
/// answer the page says why with a code and still shows the installs. The owner of the centre alone, a step like every page of the administration (decision 18).
/// </summary>
[NoTool("the store is the administration of the owner, not a tool (TOOL-04)")]
public sealed class ReadStore(DockerAppClient docker, JulOS.Desktop.DeskMemory desk, StoreMemory memory) : Service<None, StoreView>
{
    public override ServiceInfo Info => new(Op.Read, HubPermissions.Centre, Area.Admin);

    /// <summary>
    /// The address an installed app is opened at (step 5, decision 117): the origin of its live link (the id the app gave when it linked), else the one the owner confirmed at the last install, connect or reinstall of the store when nothing took the app away after, else, for the docker app, the
    /// address in the settings, else the one origin of the desk (<see cref="JulOS.Links.AppOrigins"/>) that fits the app's id, else, for a foreign app alone, the stack's address as the docker app says it. All of them rows or settings the owner or an install made, never a request; each is read as an origin, http or https only (<see cref="ToolRules.OriginOf"/>).
    /// </summary>
    internal static string? OpenAt(DockerApp a, Latest? last, string? linkOrigin, string? storeOrigin, string? dockerOrigin, IEnumerable<string> deskOrigins)
    {
        if (!a.Installed) return null;
        var fromStore = last is not null && last.Kind != "uninstall" ? storeOrigin : null;
        // the start path the entry names (a clean path, else none) is added to the address; the origin comes from the owner's rows as before
        return StoreRules.WithPath(ToolRules.OriginOf(linkOrigin) ?? ToolRules.OriginOf(fromStore) ?? (a.Id == "docker-app" ? ToolRules.OriginOf(dockerOrigin) : null) ?? StoreRules.OriginFor(a.Id, deskOrigins)
            ?? (a.Foreign && a.Address is { } stack ? StoreRules.OriginOf(stack) : null), a.Path);          // a foreign app the store did not install: where the docker app says its stack answers (https only)
    }

    /// <summary>The origin of the live link that names the app at its stack address (the one the app page and the tile open at, shared so both agree): when the docker app says where the stack runs only a link AT that address counts.</summary>
    internal static string? LinkOriginOf(DockerApp a, IReadOnlyList<string> linkOrigins)
    {
        var stack = a.Address is { } stackHost ? StoreRules.OriginOf(stackHost) : null;
        return linkOrigins.FirstOrDefault(o => stack is null || string.Equals(o, stack, StringComparison.OrdinalIgnoreCase));
    }

    protected override async ValueTask<Result<StoreView>> Run(Call<None> c)
    {
        var batch = c.Sql.Batch();
        var owner = batch.Add(StoreErrors.IsOwnerSql, r => r.GetBoolean(0), c.UserId);
        var latest = batch.Add($"select id, app, state, kind, linked, origin, outcome from ({StoreStore.LatestSql}) x", r => new Latest(r.GetGuid(0), r.GetString(1), r.GetString(2), r.GetString(3), r.GetBoolean(4), r.TextOrNull(5), r.TextOrNull(6)));
        var live = batch.Add(StoreStore.LiveLinksSql, r => (App: r.GetString(0), Origin: r.GetString(1), Scopes: r.GetFieldValue<string[]>(2), Id: r.GetGuid(3), ByStore: r.GetBoolean(4)));
        var opens = batch.Add(StoreStore.OpenSql, r => (App: r.GetString(0), Origin: r.GetString(1)));
        var recent = batch.Add(StoreStore.RecentSql, StoreStore.Read);
        var config = batch.Add(StoreSettings.ConfigSql, StoreSettings.ReadRow);
        var running = batch.Add($"select {StoreStore.Columns} from store_installs where state = 'running' order by started_at limit 20", StoreStore.Read);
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
            desk.RememberNames(catalog.Apps);
            apps = [.. catalog.Apps.Select(a =>
            {
                var last = latest.Items.FirstOrDefault(l => l.App == a.Id);
                // "linked" is a live link: the one at the address of the newest row of the store (only an uninstall that ran after the install took the app away; a reinstall keeps the link) or one that names this app by its id (an app the store did not install).
                // When the docker app says where the stack runs (its address) only a link AT that address counts: an app linked at ai-2 whose stack now answers at ai shows Connect again (docs/STORE-LINK.md)
                var stack = a.Address is { } stackHost ? StoreRules.OriginOf(stackHost) : null;
                var mine = live.Items.Where(l => l.App == a.Id).ToList();
                var grantStack = stack ?? (a.Id == "caddy" ? StoreRules.OriginFor("caddy", mine.Select(l => l.Origin)) : null);          // Caddy's entry names no address: its one link whose first host label is "caddy" (decision 138)
                var byId = mine.FirstOrDefault(l => stack is null || string.Equals(l.Origin, stack, StringComparison.OrdinalIgnoreCase));
                var rowLinked = last is not null && last.Kind != "uninstall" && last.Linked && (!a.Installed || stack is null || string.Equals(last.Origin, stack, StringComparison.OrdinalIgnoreCase));
                var linked = rowLinked || a.Installed && byId.Origin is not null;
                return new StoreApp(a.Id, a.Label, a.Version, a.Installed, linked, a.Reach, a.Protected, a.ExceptionCount, a.Blocked, a.Database, last?.Id, last?.State, StoreRules.IsSystem(a.Id, a.System), a.Summary, a.Symbol,
                    OpenAt(a, last, byId.Origin, opens.Items.FirstOrDefault(o => o.App == a.Id).Origin, settings.DockerOrigin, desk.Origins()), a.Leftover && !a.Installed, a.Foreign ? [] : StoreRules.RightsFor(a.Id, false, a.HubScopes),
                    Grant: a.Installed && StoreRules.GrantLink(a.Id, mine, grantStack, settings.DockerOrigin) is { } grantLink ? StoreRules.Missing(a.Id, a.HubScopes, grantLink.Scopes) : null, Foreign: a.Foreign, HasIcon: a.HasIcon,
                    Shots: a.Shots, Category: a.Category, Homepage: a.Homepage, DockerAccess: a.DockerAccess, About: a.About) { RenewKeeps = a.RenewKeeps, LastOutcome = last?.Outcome, Labels = a.Labels };          // the strong rights the app declares and its link at the stack address does not hold: the owner's one tap grants them (no stack address, no tap)
            })];
        }
        catch (DockerAppException e) { problem = e.Code; }
        if (problem is null) memory.Updates = apps.Count(StoreShelves.UpdateReady);
        foreach (var a in apps) memory.Remember(a.Id, a.Labels);
        return new StoreView(settings.DockerOrigin, settings.HubInner, problem, state, caddy, database, apps, recent.Items, running.Items, memory.Waiting, settings.DefaultAccess) { Batch = memory.Batch, Refused = memory.Refusals(), Now = memory.Now };
    }
}

/// <summary>The newest row of an app of the store's installs, with whether its origin is linked now.</summary>
internal sealed record Latest(Guid Id, string App, string State, string Kind, bool Linked, string? Origin = null, string? Outcome = null);

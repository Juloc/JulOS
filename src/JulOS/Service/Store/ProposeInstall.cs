using Base.Core;
using Base.Data;
using Base.Service;
using JulOS.Hub;
using JulOS.Links;

namespace JulOS.Store;

/// <summary>
/// What the owner confirms before an install or a connect (decision 37: JulOS PROPOSES the address and how the app is reached, the owner confirms with one click): the docker app's catalog entry for the app, Caddy's proposal for its address (the app's id, a number when that is taken) and the
/// entry's default of reach (none is "home"), and the rights the app will get (<see cref="StoreRules.RightsFor"/>, decision 117). For a CONNECT (<see cref="ProposeInput.Connect"/>) the address proposed is the one the app has already: the address its stack says it has, else the host of its last install here, else the one address
/// of the desk's origins that fits its id (<see cref="StoreRules.KnownHost"/>), else Caddy's. When Caddy is not connected, or does not answer, there is no proposal: the page says so (<see cref="ProposalView.Problem"/>) and the owner types an address. At most two calls to the docker
/// app, no write. The owner alone.
/// </summary>
[NoTool("the store is the administration of the owner, not a tool (TOOL-04)")]
public sealed class ProposeInstall(DockerAppClient docker, IAiEntries ai, JulOS.Desktop.DeskMemory desk, StoreMemory memory) : Service<ProposeInput, ProposalView>
{
    public override ServiceInfo Info => new(Op.Read, HubPermissions.Centre, Area.Admin);

    protected override Error? Validate(ProposeInput input) => StoreRules.AppOk(input.App) ? null : StoreErrors.NotThere;

    protected override async ValueTask<Result<ProposalView>> Run(Call<ProposeInput> c)
    {
        // the owner, the settings, the links that name an app and the host of the last install: ONE trip
        var batch = c.Sql.Batch();
        var ownerRow = batch.Add(StoreErrors.IsOwnerSql, r => r.GetBoolean(0), c.UserId);
        var configRow = batch.Add(StoreSettings.ConfigSql, StoreSettings.ReadRow);
        var live = batch.Add(StoreStore.LiveLinksSql, r => (App: r.GetString(0), Origin: r.GetString(1), Scopes: r.GetFieldValue<string[]>(2), Id: r.GetGuid(3), ByStore: r.GetBoolean(4)));
        var latest = batch.Add($"select id, app, state, kind, linked, origin from ({StoreStore.LatestSql}) x where app = $1", r => new Latest(r.GetGuid(0), r.GetString(1), r.GetString(2), r.GetString(3), r.GetBoolean(4), r.TextOrNull(5)), c.In.App);
        var storeOrigin = batch.Add("select origin from store_installs where app = $1 and kind <> 'uninstall' and state = 'done' and origin is not null order by started_at desc limit 1", r => r.GetString(0), c.In.App);
        var lastHost = batch.Add("select host from store_installs where app = $1 and kind in ('install', 'connect') and state = 'done' and host is not null order by started_at desc limit 1", r => r.GetString(0), c.In.App);
        var history = batch.Add($"select {StoreStore.Columns} from store_installs where app = $1 order by started_at desc limit 10", StoreStore.Read, c.In.App);
        await batch.RunAsync(c.Ct);
        if (!ownerRow.Items.Single()) return CentreErrors.OwnerOnly;
        var config = StoreSettings.Parse(configRow.Items);
        try
        {
            var session = await docker.OpenAsync(config, c.Ct);
            var catalog = await session.AppsAsync(c.Ct);
            if (catalog.Apps.FirstOrDefault(a => a.Id == c.In.App) is not { } app) return StoreErrors.From(new DockerAppException("not_found"));
            string? problem = null, known = null;
            var noPage = false;
            DockerProposal? proposal = null;
            if (c.In.Connect) known = StoreRules.KnownHost(app.Id, lastHost.Items.FirstOrDefault(), desk.Origins(), app.Address);
            if (known is null)
            {
                try { proposal = await session.ProposalAsync(c.In.App, c.Ct); }
                // the docker app has no address to propose for an app without a web page: a foreign app is then installed without one (decision 141); a family app needs an address for its link
                catch (DockerAppException e) when (e.Code == "no_page") { if (app.Foreign && !c.In.Connect) noPage = true; else return StoreErrors.From(e); }
                catch (DockerAppException e) when (e.Code.StartsWith("caddy_", StringComparison.Ordinal) || e.Code == "catalog_unavailable") { problem = e.Code; }
            }
            var reach = proposal?.Reach ?? app.Reach;
            var named = live.Items.Select(l => (l.App, l.Origin)).ToList();
            var mine = live.Items.Where(l => l.App == app.Id).ToList();
            var stackOrigin = app.Address is { } own ? StoreRules.OriginOf(own) : null;
            var grantStack = stackOrigin ?? (app.Id == "caddy" ? StoreRules.OriginFor("caddy", mine.Select(l => l.Origin)) : null);
            var grant = app.Installed && StoreRules.GrantLink(app.Id, mine, grantStack, config.DockerOrigin) is { } grantLink ? StoreRules.Missing(app.Id, app.HubScopes, grantLink.Scopes) : null;
            var aiOn = await ai.BaseAsync(c.Ct) is not null;
            memory.Remember(app.Id, app.Labels);
            var proposed = proposal is null ? null : c.In.Connect ? StoreRules.PlainHost(app.Id, proposal.Host, proposal.Domain) ?? proposal.Host : proposal.Host;          // a connect shows the plain name it will send
            return new ProposalView(app.Id, proposal?.Label ?? app.Label, known ?? proposed ?? "", proposal?.Domain ?? "", reach, proposal?.Protected ?? app.Protected, problem, app.Installed, app.Blocked, app.ExceptionCount, app.Database, catalog.DatabaseConfigured,
                aiOn, System: StoreRules.IsSystem(app.Id, app.System), Rights: app.Foreign ? [] : StoreRules.RightsFor(app.Id, aiOn, app.HubScopes), Linked: StoreRules.LinkedAtStack(app.Id, named, stackOrigin), Leftover: app.Leftover && !app.Installed, Foreign: app.Foreign, NoPage: noPage, HasIcon: app.HasIcon, Shots: app.Shots, Category: app.Category, Homepage: app.Homepage, DockerAccess: app.DockerAccess,
                OpenAt: ReadStore.OpenAt(app, latest.Items.FirstOrDefault(), ReadStore.LinkOriginOf(app, [.. live.Items.Where(l => l.App == app.Id).Select(l => l.Origin)]), storeOrigin.Items.FirstOrDefault(), config.DockerOrigin, desk.Origins()),
                Version: app.Version, Summary: app.Summary, About: app.About, Grant: grant, History: history.Items, DockerOrigin: config.DockerOrigin, DefaultAccess: config.DefaultAccess) { RenewKeeps = app.RenewKeeps, Labels = app.Labels };
        }
        catch (DockerAppException e) when (e.Code != "not_found") { return new ProposalView(c.In.App, c.In.App, "", "", StoreRules.Home, false, e.Code, false, null, 0, false, true, false, Open: false, History: history.Items, DockerOrigin: config.DockerOrigin); }
        catch (DockerAppException e) { return StoreErrors.From(e); }
    }
}

/// <summary>One app of the docker app's catalog by its id (<c>GET /apps</c>, one call, no proposal): what the questions before a reinstall and an uninstall name; when the docker app does not answer the app is named by its id. The owner alone.</summary>
[NoTool("the store is the administration of the owner, not a tool (TOOL-04)")]
public sealed class ReadStoreApp(DockerAppClient docker) : Service<ProposeInput, DockerApp>
{
    public override ServiceInfo Info => new(Op.Read, HubPermissions.Centre, Area.Admin);

    protected override Error? Validate(ProposeInput input) => StoreRules.AppOk(input.App) ? null : StoreErrors.NotThere;

    protected override async ValueTask<Result<DockerApp>> Run(Call<ProposeInput> c)
    {
        var (owner, config) = await StoreErrors.OwnerAndConfigAsync(c.Sql, c.UserId, c.Ct);
        if (!owner) return CentreErrors.OwnerOnly;
        try
        {
            return (await (await docker.OpenAsync(config, c.Ct)).AppsAsync(c.Ct)).Apps.FirstOrDefault(a => a.Id == c.In.App) is { } app ? app : StoreErrors.From(new DockerAppException("not_found"));
        }
        // the question is still asked when the docker app does not answer: the post then says why in words (a question that is an error page helps nobody)
        catch (DockerAppException e) when (e.Code != "not_found") { return new DockerApp(c.In.App, c.In.App, null, true, false, StoreRules.Home, false, 0, null, null); }
        catch (DockerAppException e) { return StoreErrors.From(e); }
    }
}

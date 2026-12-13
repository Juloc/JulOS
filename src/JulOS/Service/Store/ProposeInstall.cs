using Base.Core;
using Base.Service;
using JulOS.Hub;
using JulOS.Links;

namespace JulOS.Store;

/// <summary>
/// What the owner confirms before an install (decision 37: JulOS PROPOSES the address and how the app is reached, the owner confirms with one click): the docker app's catalog entry for the app, Caddy's proposal for its address (the app's id, a number when that is taken) and the
/// entry's default of reach (none is "home"). When Caddy is not connected, or does not answer, there is no proposal: the page says so (<see cref="ProposalView.Problem"/>) and the owner types an address. Two calls to the docker app, no write. The owner alone.
/// </summary>
[NoTool("the store is the administration of the owner, not a tool (TOOL-04)")]
public sealed class ProposeInstall(DockerAppClient docker, IAiEntries ai) : Service<ProposeInput, ProposalView>
{
    public override ServiceInfo Info => new(Op.Read, HubPermissions.Centre, Area.Admin);

    protected override Error? Validate(ProposeInput input) => StoreRules.AppOk(input.App) ? null : StoreErrors.NotThere;

    protected override async ValueTask<Result<ProposalView>> Run(Call<ProposeInput> c)
    {
        var (owner, config) = await StoreErrors.OwnerAndConfigAsync(c.Sql, c.UserId, c.Ct);
        if (!owner) return CentreErrors.OwnerOnly;
        try
        {
            var session = await docker.OpenAsync(config, c.Ct);
            var catalog = await session.AppsAsync(c.Ct);
            if (catalog.Apps.FirstOrDefault(a => a.Id == c.In.App) is not { } app) return StoreErrors.From(new DockerAppException("not_found"));
            string? problem = null;
            DockerProposal? proposal = null;
            try { proposal = await session.ProposalAsync(c.In.App, c.Ct); }
            catch (DockerAppException e) when (e.Code.StartsWith("caddy_", StringComparison.Ordinal) || e.Code == "catalog_unavailable") { problem = e.Code; }
            var reach = proposal?.Reach ?? app.Reach;
            return new ProposalView(app.Id, proposal?.Label ?? app.Label, proposal?.Host ?? "", proposal?.Domain ?? "", reach, proposal?.Protected ?? app.Protected, problem, app.Installed, app.Blocked, app.ExceptionCount, app.Database, catalog.DatabaseConfigured,
                await ai.BaseAsync(c.Ct) is not null, System: StoreRules.IsSystem(app.Id, app.System));
        }
        catch (DockerAppException e) when (e.Code != "not_found") { return new ProposalView(c.In.App, c.In.App, "", "", StoreRules.Home, false, e.Code, false, null, 0, false, true, false, Open: false); }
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

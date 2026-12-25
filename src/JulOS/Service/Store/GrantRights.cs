using Base.Accounts;
using Base.Core;
using Base.Data;
using Base.Service;
using JulOS.Hub;
using JulOS.Links;

namespace JulOS.Store;

/// <summary>What one tap on "Grant" did: the rights added (none when there was nothing to give) and the app's name.</summary>
public sealed record Granted(string[] Added, string Label)
{
    /// <summary>The name per language, for the page.</summary>
    public AppSummary? Labels { get; init; }
}

/// <summary>
/// The owner's one tap on "Grant" at the tile of a linked app (decision 119, docs/STORE-LINK.md): the strong rights the app declares in the docker app's catalog (<c>hubScopes</c>: agents, machines, vault) and, for the AI app, its own role <c>aihost</c>, which its live link does not hold yet,
/// (or, with <see cref="GrantInput.Only"/>, that one declared right and no other: the Google page, where a consent link at the catalog's address counts too, decision 160) are added to that link (the base's <see cref="ConnectStore.WidenAsync"/>, decision 776: the key stays, the rights grow, JulOS's doors read them at every call, so the app needs no reconnect). A strong right comes only this way (or on the consent page, or with a store tap on Install or Connect), never through the docker
/// app's door. Granting <c>aihost</c> makes the app THE AI app in the same transaction, as the install of the store does (<c>tools.ai_origin</c>, a history line). The link is one the STORE made (<c>by_store</c>) at the address the stack runs at; with no stack address nothing is granted (<c>no_stack_address</c>), so a link planted at another address never gets a strong right. No step-up (the owner chose one tap: the rights
/// are shown on the tile before). The docker app and Caddy were linked on the consent page, not by the store: for them (decision 138) the live link at the stack address of the catalog is the one, and the plain rights they declare but lack (tools, notices, reports) are granted too; the strong ones only when the catalog declares them. History: <c>store.grant</c> with the app, the address and the rights. The owner of the centre alone. Gives the rights that were added (none when the link held them all) and the app's name.
/// </summary>
[NoTool("the store is the administration of the owner, not a tool (TOOL-04)")]
public sealed class GrantRights(AuditStore audit, ConnectStore connect, DockerAppClient docker, JulOS.Desktop.DeskMemory desk) : Service<GrantInput, Granted>
{
    protected override Error? Validate(GrantInput input) => StoreRules.AppOk(input.App) && input.Only is null or LinkRules.Google ? null : StoreErrors.NotThere;          // a tap for one right alone is the Google page's

    public override ServiceInfo Info => new(Op.Write, HubPermissions.Centre, Area.Admin);

    protected override async ValueTask<Result<Granted>> Run(Call<GrantInput> c)
    {
        if (!await AppRegistry.IsOwnerAsync(c.Tx, c.UserId, c.Ct)) return CentreErrors.OwnerOnly;
        var config = StoreSettings.Parse(await c.Tx.QueryAsync(StoreSettings.ConfigSql, StoreSettings.ReadRow, c.Ct));
        try
        {
            var entry = (await (await docker.OpenAsync(config, c.Ct)).AppsAsync(c.Ct)).Apps.FirstOrDefault(a => a.Id == c.In.App);
            if (entry is null && c.In.App != "docker-app") return StoreErrors.From(new DockerAppException("not_found"));          // the docker app may be missing from its own catalog (decision 138)
            var links = await c.Tx.QueryAsync(StoreStore.LiveLinksSql, r => (App: r.GetString(0), Origin: r.GetString(1), Scopes: r.GetFieldValue<string[]>(2), Id: r.GetGuid(3), ByStore: r.GetBoolean(4)), c.Ct);
            var stack = entry?.Address is { } host ? StoreRules.OriginOf(host) : null;
            if (stack is null && c.In.App == "caddy") stack = StoreRules.OriginFor("caddy", links.Where(l => l.App == "caddy").Select(l => l.Origin));          // Caddy's entry names no address: the one live link whose first host label is "caddy" (decision 138)
            var dockerOrigin = c.In.App == "docker-app" ? config.DockerOrigin : null;          // the docker app's own address, when the catalog names none (decision 138); its link there may name it by another id (a consent link: "docker")
            if (stack is null && dockerOrigin is null) return StoreErrors.NoStackAddress;          // a link somebody planted at an address of their choice must never get a right
            var found = StoreRules.GrantLink(c.In.App, links.Where(l => l.App == c.In.App || dockerOrigin is not null && string.Equals(l.Origin, dockerOrigin, StringComparison.OrdinalIgnoreCase)), stack, dockerOrigin)          // only a link the store made at the stack address; the docker app and Caddy: the live link there, whoever made it
                ?? (c.In.Only == LinkRules.Google ? StoreRules.GoogleConsentLink(c.In.App, links, entry?.Address is { } named ? StoreRules.OriginOf(named) : null) : null);          // google alone: a consent link at the catalog's address too (decision 160)
            if (found is not { } link) return StoreErrors.NotLinked;
            var label = entry?.Label ?? c.In.App;
            var missing = StoreRules.Missing(c.In.App, entry?.HubScopes, link.Scopes);
            if (c.In.Only is { } only)
            {
                if (!(entry?.HubScopes ?? []).Contains(only) && !link.Scopes.Contains(only)) return StoreErrors.NotDeclared;          // one right alone: only one the app says it needs
                missing = [.. missing.Where(m => m == only)];
            }
            if (missing.Length == 0) return new Granted(missing, label) { Labels = desk.NamesOf(c.In.App) };
            // the base writes its own table: it adds only what this app offers and only to the live row, in this transaction, with its history line and the hook of the change
            if (await connect.WidenAsync(c.Tx, link.Origin, missing, c.Ct, c.Caller.Name, c.Client.Address) is not { } widened) return StoreErrors.NotLinked;
            missing = missing.Where(m => widened.Scopes.Contains(m) && !link.Scopes.Contains(m)).ToArray();
            if (missing.Length == 0) return new Granted(missing, label) { Labels = desk.NamesOf(c.In.App) };
            if (missing.Contains(LinkRules.AiHost) && StoreRules.IsAiApp(c.In.App)) await LinkStore.SetAiOriginAsync(c.Tx, audit, link.Origin, "by the owner's grant in the store", c.Ct);
            await audit.AddAsync(c.Tx, c.Caller.Name, "store.grant", c.Client.Address, $"{c.In.App} ({link.Origin}) rights={string.Join(',', missing)}", c.Ct);
            return new Granted(missing, label) { Labels = desk.NamesOf(c.In.App) };
        }
        catch (DockerAppException e) { return StoreErrors.From(e); }
    }
}

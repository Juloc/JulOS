using Base.Accounts;
using Base.Core;
using Base.Data;
using Base.Service;
using JulOS.Hub;
using JulOS.Links;

namespace JulOS.Store;

/// <summary>
/// The owner's one tap on "Grant" at the tile of a linked app (decision 119, docs/STORE-LINK.md): the strong rights the app declares in the docker app's catalog (<c>hubScopes</c>: agents, machines, vault) and, for the AI app, its own role <c>aihost</c>, which its live link does not hold yet,
/// are added to that link (<see cref="LinkStore.WidenAsync"/>: the key stays, the rights grow, JulOS's doors read them at every call, so the app needs no reconnect). A strong right comes only this way (or on the consent page, or with a store tap on Install or Connect), never through the docker
/// app's door. Granting <c>aihost</c> makes the app THE AI app in the same transaction, as the install of the store does (<c>tools.ai_origin</c>, a history line). The link is one the STORE made (<c>by_store</c>) at the address the stack runs at; with no stack address nothing is granted (<c>no_stack_address</c>), so a link planted at another address never gets a strong right. No step-up (the owner chose one tap: the rights
/// are shown on the tile before). History: <c>store.grant</c> with the app, the address and the rights. The owner of the centre alone. Gives the rights that were added (none when the link held them all).
/// </summary>
[NoTool("the store is the administration of the owner, not a tool (TOOL-04)")]
public sealed class GrantRights(AuditStore audit, ConnectStore connect, DockerAppClient docker) : Service<AppInput, string[]>
{
    protected override Error? Validate(AppInput input) => StoreRules.AppOk(input.App) ? null : StoreErrors.NotThere;

    public override ServiceInfo Info => new(Op.Write, HubPermissions.Centre, Area.Admin);

    protected override async ValueTask<Result<string[]>> Run(Call<AppInput> c)
    {
        if (!await AppRegistry.IsOwnerAsync(c.Tx, c.UserId, c.Ct)) return CentreErrors.OwnerOnly;
        var config = StoreSettings.Parse(await c.Tx.QueryAsync(StoreSettings.ConfigSql, StoreSettings.ReadRow, c.Ct));
        try
        {
            var entry = (await (await docker.OpenAsync(config, c.Ct)).AppsAsync(c.Ct)).Apps.FirstOrDefault(a => a.Id == c.In.App);
            if (entry is null) return StoreErrors.From(new DockerAppException("not_found"));
            var stack = entry.Address is { } host ? StoreRules.OriginOf(host) : null;
            if (stack is null) return StoreErrors.NoStackAddress;          // a link somebody planted at an address of their choice must never get a strong right
            var links = await c.Tx.QueryAsync(StoreStore.LiveLinksSql, r => (App: r.GetString(0), Origin: r.GetString(1), Scopes: r.GetFieldValue<string[]>(2), Id: r.GetGuid(3), ByStore: r.GetBoolean(4)), c.Ct);
            if (StoreRules.GrantLink(links.Where(l => l.App == c.In.App), stack) is not { } link) return StoreErrors.NotLinked;          // only a link the store made, at the stack address
            var missing = StoreRules.Missing(c.In.App, entry.HubScopes, link.Scopes);
            if (missing.Length == 0) return missing;
            if (await LinkStore.WidenAsync(c.Tx, connect, link.Id, missing, c.Ct) is null) return StoreErrors.NotLinked;
            if (missing.Contains(LinkRules.AiHost) && StoreRules.IsAiApp(c.In.App)) await LinkStore.SetAiOriginAsync(c.Tx, audit, link.Origin, "by the owner's grant in the store", c.Ct);
            await audit.AddAsync(c.Tx, c.Caller.Name, "store.grant", c.Client.Address, $"{c.In.App} ({link.Origin}) rights={string.Join(',', missing)}", c.Ct);
            return missing;
        }
        catch (DockerAppException e) { return StoreErrors.From(e); }
    }
}

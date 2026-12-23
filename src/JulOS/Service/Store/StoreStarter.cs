using Base.Accounts;
using Base.Core;
using Base.Data;
using Base.Service;
using JulOS.Hub;
using JulOS.Links;
using JulOS.Tools;

namespace JulOS.Store;

/// <summary>
/// The one start of the store (<see cref="InstallApp"/> and <see cref="ConnectApp"/> are two doors to it, C-14): finds the address (typed, or, for the tile's one tap, the app's own or Caddy's proposal), checks it, makes the install code with the rights
/// <see cref="StoreRules.RightsFor"/> says (the app's own declaration, cut to what JulOS offers a store code), asks the docker app (<c>POST /installs</c>, with <c>connect: true</c> for a connect) and keeps the row of the job with the rights. It works inside the transaction of
/// the service that calls it, so when the docker app refuses or does not answer the code is never made and no row is left. A live link of this address is replaced only when the store made it (a code that says so); one made on the consent page or by the owner's own code is not
/// touched. A connect is refused for JulOS, the docker app and Caddy, for an app that the docker app does not run (<c>not_installed</c>) and for an app that a live link names already (unless the owner typed another address: then the link is made there, the old one stays). The history gets <c>store.install</c> or <c>store.connect</c> with the app, the address, how it is
/// reached and the rights: never the code.
/// </summary>
public sealed class StoreStarter(AuditStore audit, TimeProvider clock, ConnectStore connect, ToolSettings tools, IAiEntries ai, DockerAppClient docker, JulOS.Desktop.DeskMemory desk, JulOS.Desktop.AboutClient about)
{
    /// <summary>The check of what the owner typed, every wrong field named at once (FORM-02). No host at all is the tile's tap: the address and the reach are found by <see cref="RunAsync"/>.</summary>
    public static Error? Check(InstallInput input)
    {
        var v = new Validator();
        if (!StoreRules.AppOk(input.App)) v.Fail("app", "store.app");
        if (input.Access is not null && !StoreAccess.Ok(input.Access)) v.Fail("access", "store.access");
        if (input.Host is not null && !StoreRules.HostOk(input.Host)) v.Fail("host", "store.host");
        if (input.Reach is not null)
        {
            if (!StoreRules.ReachOk(input.Reach)) v.Fail("reach", "store.reach");
            if (input.Protected && input.Reach != StoreRules.Internet) v.Fail("protected", "store.protected");
        }
        return v.Error;
    }

    public async ValueTask<Result<Guid>> RunAsync(Call<InstallInput> c, bool connectMode)
    {
        if (!await AppRegistry.IsOwnerAsync(c.Tx, c.UserId, c.Ct)) return CentreErrors.OwnerOnly;
        if (connectMode && !StoreRules.Connectable(c.In.App)) return StoreErrors.NotConnectable;
        var config = StoreSettings.Parse(await c.Tx.QueryAsync(StoreSettings.ConfigSql, StoreSettings.ReadRow, c.Ct));
        var centre = config.Issuer;
        if (centre is null || ConnectRules.OriginOf(centre) is not { } hub) return LinkErrors.CentreOff;
        if (await StoreStore.RunningAsync(c.Tx, c.In.App, c.Ct)) return StoreErrors.Busy;
        // a connect gives a link to an app that has none at the place it runs: one that a live link names by its id AT the address of its stack has it already (a link at another origin is moved, below)
        var liveLinks = connectMode ? await c.Tx.QueryAsync(StoreStore.LiveLinksSql, r => (App: r.GetString(0), Origin: r.GetString(1)), c.Ct) : [];

        try
        {
            var session = await docker.OpenAsync(config, c.Ct);
            var catalog = await session.AppsAsync(c.Ct);
            if (catalog.Apps.FirstOrDefault(a => a.Id == c.In.App) is not { } entry) return StoreErrors.From(new DockerAppException("not_found"));
            if (connectMode && entry.Foreign) return StoreErrors.NotConnectable;          // a foreign app has no link to make: the docker app registers its sign-in client at its own door (decision 129)
            if (connectMode && !entry.Installed) return StoreErrors.From(new DockerAppException("not_installed"));
            // linked already: refused, unless the owner TYPED an address that no live link of this app sits at: then the link is moved there (a new link beside the old one; the old one is the newer's leftover, Diagnose shows it as replaced)
            if (connectMode && StoreRules.LinkedAtStack(entry.Id, liveLinks, entry.Address is { } stack ? StoreRules.OriginOf(stack) : null)
                && !StoreRules.MovesLink(entry.Id, liveLinks, c.In.Host)) return StoreErrors.AlreadyLinked;

            // the address: typed by the owner, or (the tile's tap) the app's own for a connect, else the proposal of the docker app and Caddy
            var (host, reach, isProtected) = (c.In.Host, c.In.Reach, c.In.Protected);
            // a foreign app with no web page (decision 141): the install page said so (NoPage, no proposal asked again); the tile's tap asks once and the docker app's no_page says the same
            var noAddress = !connectMode && entry.Foreign && host is null && c.In.NoPage;
            if (host is null && !noAddress)
            {
                var last = (await c.Tx.QueryAsync("select host, reach, protected from store_installs where app = $1 and kind in ('install', 'connect') and state = 'done' and host is not null order by started_at desc limit 1",
                    r => (Host: r.GetString(0), Reach: r.TextOrNull(1), Protected: r.GetBoolean(2)), c.Ct, c.In.App)).Cast<(string Host, string? Reach, bool Protected)?>().FirstOrDefault();
                if (connectMode && StoreRules.KnownHost(entry.Id, last?.Host, desk.Origins(), entry.Address) is { } known)
                    (host, reach, isProtected) = (known, last?.Reach is { } r0 && StoreRules.ReachOk(r0) ? r0 : entry.Reach, last is { } l ? l.Protected : entry.Protected);
                else
                {
                    DockerProposal? proposal = null;
                    try { proposal = await session.ProposalAsync(c.In.App, c.Ct); }          // a refusal of Caddy comes out as its own code, the page shows it and the form to type an address
                    catch (DockerAppException e) when (e.Code == "no_page" && !connectMode && entry.Foreign) { noAddress = true; }
                    // a connect never takes the deduped proposal (ai-2): the plain name of the app under the store's domain; the docker app repoints a dead route of the same app there, or refuses with host_taken
                    if (proposal is not null) (host, reach, isProtected) = (connectMode ? StoreRules.PlainHost(entry.Id, proposal.Host, proposal.Domain) ?? proposal.Host : proposal.Host, proposal.Reach, proposal.Protected);
                }
                if (isProtected && reach != StoreRules.Internet) isProtected = false;
            }
            // who reaches a new app (decision 150): the person's answer; else what was sent the old way (a reach); else the safe default, never the catalog's "open". A connect keeps what the app has
            if (!connectMode && (c.In.Access is not null || c.In.Reach is null)) (reach, isProtected) = StoreAccess.Of(c.In.Access ?? config.DefaultAccess);
            else if (!connectMode) (reach, isProtected) = (c.In.Reach, c.In.Protected);
            if (noAddress) (host, reach, isProtected) = (null, null, false);
            var origin = host is null ? null : StoreRules.OriginOf(host);
            // a running app that is too old is refused before any code is made: it could not take the link by install.json. An about that cannot be read does not block (decision 125)
            if (connectMode && origin is not null && JulOS.Links.BaseVersions.TooOld(await about.BaseVersionAsync(origin, c.Ct))) return StoreErrors.BaseTooOld;
            var site = (await c.Tx.QueryAsync("select value #>> '{}' from instance_settings where key = 'site.address'", r => r.GetString(0), c.Ct)).FirstOrDefault();
            // JulOS, the AI app, this installation and the docker app itself are never "installed" (an install code for the docker app's own address would link something else in its place)
            // the install of the AI app itself may sit at the address that is the AI app's already (decision 113: a second install of it); every other app may not
            if (origin is not null && LinkRules.OwnOrigin(origin, centre, await tools.AiOriginAsync(c.Ct), site, StoreRules.IsAiApp(c.In.App)) || string.Equals(config.DockerOrigin, origin, StringComparison.OrdinalIgnoreCase)) return StoreErrors.Field("host", "link.own");

            // an address that is linked already is not taken over by accident: a link the store made is replaced (by a code that says so); any other is taken back only when the owner ticked the box (the same take-back as Settings > Connected apps, in this transaction, audited the same)
            var live = origin is null ? [] : await c.Tx.QueryAsync("""
                select a.id, a.name, coalesce(l.by_store, false) from connected_apps a left join app_links l on l.connected_app_id = a.id
                where lower(a.origin) = lower($1) and a.key_hash is not null and a.revoked_at is null
                """, r => (Id: r.GetGuid(0), Name: r.GetString(1), ByStore: r.GetBoolean(2)), c.Ct, origin);
            var replace = live.Count > 0;
            if (live.Count > 0 && !live[0].ByStore)
            {
                // the name of the linked app travels in the message, the page names it beside the box
                // the address the docker app says this very stack runs at (its "address") serves this app and nothing else: a link there made another way (by hand before the store, decision 120) is replaced by the owner's tap; any other address keeps the tick
                var atStack = connectMode && entry.Address is { } stackAddress && StoreRules.OriginOf(stackAddress) is { } stackOrigin && string.Equals(stackOrigin, origin, StringComparison.OrdinalIgnoreCase);
                if (!c.In.ReplaceLink && !atStack) return new Error(ErrorKind.Invalid, "invalid", live[0].Name, new Dictionary<string, string> { ["replace_link"] = "store.link_exists" });
                if (await connect.RevokeByIdAsync(c.Tx, live[0].Id, c.Ct) is not { } old) return LinkErrors.AlreadyLinked;
                await audit.AddAsync(c.Tx, c.Caller.Name, "connect.revoke", c.Client.Address, $"{old.Name} ({old.Origin}), by the store {(connectMode ? "connect" : "install")}", c.Ct);
                await connect.NotifyChangedAsync(c.Tx, old, old.Scopes, [], c.Ct);
                replace = false;
            }

            var name = ConnectRules.NameProblem(entry.Label) is null ? entry.Label : entry.Id;
            // a foreign app gets NO install code and no right of the family: it has no base code to take a link. The tap only starts the install; the docker app makes the app's sign-in client itself through its door (decision 129)
            IReadOnlyList<string> rights = [];
            DockerHubLink? hubLink = null;
            if (!entry.Foreign)
            {
                // a connect asks the running app how it wants to be linked (the connect block of its about, base decision 772): its roles and the plain rights it declares; no answer or a bad block: what the catalog says, as before.
                // The sign-in address stays the one every base app has (HubPaths.Callback): the block's "back" is the way back of the connect page, not the callback of the sign-in
                var own = connectMode ? await about.ConnectAsync(origin!, c.Ct) : null;
                var wanted = StoreRules.CodeFor(entry.Id, name, origin!, await ai.BaseAsync(c.Ct) is not null, StoreRules.DeclaredFor(entry.HubScopes, own?.Scopes), own is null ? null : string.Join(',', own.Roles));
                var request = LinkRules.CleanInstall(wanted, new Validator(), byStore: true) with { Replace = replace };
                var code = LinkRules.NewCode();
                if (!await InstallCodes.IssueAsync(c.Tx, LinkRules.Hash(code), request, null, c.UserId, clock.GetUtcNow(), c.Ct, byStore: true)) return LinkErrors.TooMany;
                rights = request.Scopes;
                hubLink = new DockerHubLink(hub, code, config.HubInner);
            }

            var job = await session.StartAsync(new DockerStart(entry.Id, host, reach, isProtected, hubLink, false, connectMode), c.Ct);
            var id = Ids.New();
            var kind = connectMode ? "connect" : "install";
            await StoreStore.AddAsync(c.Tx, id, kind, entry.Id, name, host, origin, reach, isProtected, job, c.UserId, clock.GetUtcNow(), c.Ct, rights);
            await audit.AddAsync(c.Tx, c.Caller.Name, "store." + kind, c.Client.Address, $"{name} ({origin ?? "no address"}) reach={reach}{(isProtected ? " protected" : "")}{(entry.Foreign ? " foreign" : "")} rights={string.Join(',', rights)}", c.Ct);
            return id;
        }
        catch (DockerAppException e) { return StoreErrors.From(e); }
    }
}

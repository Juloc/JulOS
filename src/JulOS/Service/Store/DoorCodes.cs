using Base.Accounts;
using Base.Core;
using Base.Data;
using Base.Service;
using JulOS.Links;
using JulOS.Tools;

namespace JulOS.Store;

/// <summary>
/// The docker app's MCP tools ask for an install code (<see cref="StorePaths.LinkCode"/>, decision 119, docs/STORE-LINK.md). JulOS reads the docker app's catalog itself: the app must be in it (<c>not_in_catalog</c>); the address is checked by the store's own rules: https and a full host name
/// (<c>bad_origin</c>), never JulOS's, the AI app's, the site's or the docker app's own (<c>own_origin</c>), never the live address of another link (<c>taken_origin</c>; a link this very key installed for the same app is replaced), never an app id that is live at another address (<c>app_linked_elsewhere</c>) unless the address is where the app's stack runs now. The code is the store's kind (<c>by_store</c>, 30 minutes,
/// once, a newer one for the address takes the older's place) and carries the PLAIN rights only (<see cref="StoreRules.DoorRights"/>): the strong ones the app declares, and the AI app's own role, are NOT in it and are answered as <c>pending</c>, to be granted by the owner's tap in the store.
/// At most <see cref="StorePaths.CodesPerHour"/> calls an hour for one key (<c>too_many</c>). Every call is a line of the history (<c>store.door.code</c>, the key, the app, the address and the outcome; never the code). Written for the docker app's key alone: the door's check passed a moment ago and is
/// made again here. No answer of the catalog is <c>install_off</c>.
/// </summary>
[NoTool("a door of the sign-in centre for the docker app, never a tool (TOOL-04)")]
public sealed class IssueDoorCode(AuditStore audit, TimeProvider clock, ToolSettings tools, IAiEntries ai, DockerAppClient docker) : Service<DoorCodeAsk, DoorAnswer<DoorCodeDone>>
{
    public const string Event = "store.door.code";

    public override ServiceInfo Info => ServiceInfo.Door(Op.Write) with { Secret = true };

    internal static DoorAnswer<DoorCodeDone> No(int status, string code, string message, int? retry = null) => DoorAnswer<DoorCodeDone>.No(new DoorRefusal(status, code, message, retry));

    protected override async ValueTask<Result<DoorAnswer<DoorCodeDone>>> Run(Call<DoorCodeAsk> c)
    {
        var now = clock.GetUtcNow();
        var config = StoreSettings.Parse(await c.Tx.QueryAsync(StoreSettings.ConfigSql, StoreSettings.ReadRow, c.Ct));
        var key = (await c.Tx.QueryAsync("select origin, name, scopes from connected_apps where id = $1 and key_hash is not null and revoked_at is null", r => (Origin: r.GetString(0), Name: r.GetString(1), Scopes: r.GetFieldValue<string[]>(2)), c.Ct, c.In.KeyId)).FirstOrDefault();
        if (key.Origin is null || !key.Scopes.Contains(LinkRules.Install) || !LinkRules.InstallAllowed(key.Origin, config.DockerOrigin)) return No(401, "unauthorized", "The key is not valid.");

        // the shape of the body first; nothing of a wrong body goes into the history
        var host = StoreRules.AddressHost(c.In.Origin);
        var origin = host is null ? null : StoreRules.OriginOf(host);
        if (!StoreRules.AppOk(c.In.App)) return No(400, "bad_request", "app is missing or not an app id.");
        if (c.In.Label is { } l && ConnectRules.NameProblem(l) is not null) return No(400, "bad_request", "label is not a name an app may give itself.");
        if (origin is null || c.In.Origin!.Trim().TrimEnd('/').ToLowerInvariant() != origin) return No(400, "bad_origin", "origin is missing or not an https origin with a full host name.");
        var app = c.In.App!;

        async ValueTask<DoorAnswer<DoorCodeDone>> Refuse(int status, string code, string message, int? retry = null)
        {
            await audit.AddAsync(c.Tx, key.Name, Event, c.Client.Address, $"key={c.In.KeyId:N} app={app} origin={origin} refused={code}", c.Ct);
            return No(status, code, message, retry);
        }

        // the limit is the count of the lines of this key in the last hour; parallel calls of one key wait for each other here (a lock of the transaction), so none passes the limit together
        await c.Tx.QueryAsync("select 1 from (select pg_advisory_xact_lock(hashtextextended($1, 0))) x", r => r.GetInt32(0), c.Ct, Event + ":" + c.In.KeyId.ToString("N"));
        var used = (await c.Tx.QueryAsync("select count(*)::int from account_audit where event = $1 and at > $2 and detail like $3", r => r.GetInt32(0), c.Ct, Event, now - TimeSpan.FromHours(1), $"key={c.In.KeyId:N} %"))[0];
        if (used >= StorePaths.CodesPerHour) return No(429, "too_many", "Too many codes, slow down.", 60);
        if (config.Issuer is not { } centre || ConnectRules.OriginOf(centre) is not { } hub) return await Refuse(409, "install_off", "The sign-in centre of JulOS has no address yet.");

        DockerApp? entry;
        try { entry = (await (await docker.OpenAsync(config, c.Ct)).AppsAsync(c.Ct)).Apps.FirstOrDefault(a => a.Id == app); }
        catch (DockerAppException) { return await Refuse(503, "install_off", "JulOS cannot read the catalog of the docker app."); }
        if (entry is null || !StoreRules.Connectable(app)) return await Refuse(404, "not_in_catalog", "The catalog does not have an app JulOS links by this id.");

        var site = (await c.Tx.QueryAsync("select value #>> '{}' from instance_settings where key = 'site.address'", r => r.GetString(0), c.Ct)).FirstOrDefault();
        // the code carries no aihost (it is pending), so the AI app's own address is no exception here: the same test as the exchange will make
        if (LinkRules.OwnOrigin(origin, centre, await tools.AiOriginAsync(c.Ct), site) || string.Equals(config.DockerOrigin, origin, StringComparison.OrdinalIgnoreCase)) return await Refuse(409, "own_origin", "That address is JulOS's own, the AI app's or the docker app's.");

        var live = await c.Tx.QueryAsync("""
            select a.id, l.app_id, l.installed_by from connected_apps a left join app_links l on l.connected_app_id = a.id
            where lower(a.origin) = lower($1) and a.key_hash is not null and a.revoked_at is null
            """, r => (Id: r.GetGuid(0), App: r.TextOrNull(1), By: r.IsDBNull(2) ? (Guid?)null : r.GetGuid(2)), c.Ct, origin);
        // an app id that is live at another address is not linked a second time through this door, unless the new address is where the app's stack runs now (the re-link of docs/STORE-LINK.md): else the one tap on Grant could land on a planted link
        var elsewhere = (await c.Tx.QueryAsync("select count(*)::int from app_links l join connected_apps a on a.id = l.connected_app_id where l.app_id = $1 and lower(a.origin) <> lower($2) and a.key_hash is not null and a.revoked_at is null", r => r.GetInt32(0), c.Ct, app, origin))[0];
        if (elsewhere > 0 && !(entry.Address is { } stackHost && string.Equals(StoreRules.OriginOf(stackHost), origin, StringComparison.OrdinalIgnoreCase))) return await Refuse(409, "app_linked_elsewhere", "That app is linked at another address already.");
        var replace = false;
        if (live.Count > 0)
        {
            if (live[0].App != app || live[0].By != c.In.KeyId) return await Refuse(409, "taken_origin", "That address is linked already.");
            replace = true;          // the same app, installed through this door: a new code may renew its link
        }

        var (granted, pending) = StoreRules.DoorRights(app, await ai.BaseAsync(c.Ct) is not null, entry.HubScopes);
        var name = c.In.Label ?? (ConnectRules.NameProblem(entry.Label) is null ? entry.Label : entry.Id);
        var v = new Validator();
        var request = LinkRules.CleanInstall(StoreRules.CodeFor(app, name, origin, false, entry.HubScopes) with { Scopes = granted }, v, byStore: true) with { Replace = replace };
        if (v.Error is not null) return await Refuse(400, "bad_origin", "The address cannot be linked.");
        var code = LinkRules.NewCode();
        if (!await InstallCodes.IssueAsync(c.Tx, LinkRules.Hash(code), request, c.In.KeyId, null, now, c.Ct, byStore: true)) return await Refuse(429, "too_many", "Too many install codes are open.", 60);
        await audit.AddAsync(c.Tx, key.Name, Event, c.Client.Address, $"key={c.In.KeyId:N} app={app} origin={origin} rights={string.Join(',', request.Scopes)} pending={string.Join(',', pending)}", c.Ct);
        return DoorAnswer<DoorCodeDone>.Yes(new DoorCodeDone(hub, code, config.HubInner, pending));
    }
}

/// <summary>
/// The docker app asks whether an origin is linked (<see cref="StorePaths.LinkState"/>, decision 119): it is answered only for a link the docker app's OWN codes made, that is a link of the store (<c>by_store</c>) that a key at the docker app's address installed. Any other address (JulOS does not
/// know it, its key ended, or somebody else linked it) is <c>linked: false</c> and nothing else is said: the door cannot be used to map which apps and rights JulOS holds. For the own link the app id and its rights are answered. The origin must be an https origin as the store makes them
/// (<c>bad_origin</c> otherwise). At most <see cref="StorePaths.StatesPerHour"/> calls an hour for one key (<c>too_many</c>, counted under a lock of the key), and one line of the history per call (<c>store.door.state</c>: key, address, whether it is linked). Only the docker app's key comes in.
/// </summary>
[NoTool("a door of the sign-in centre for the docker app, never a tool (TOOL-04)")]
public sealed class ReadLinkState(AuditStore audit, TimeProvider clock) : Service<LinkStateAsk, DoorAnswer<LinkStateDone>>
{
    public const string Event = "store.door.state";

    public override ServiceInfo Info => ServiceInfo.Door(Op.Write);

    protected override async ValueTask<Result<DoorAnswer<LinkStateDone>>> Run(Call<LinkStateAsk> c)
    {
        var config = StoreSettings.Parse(await c.Tx.QueryAsync(StoreSettings.ConfigSql, StoreSettings.ReadRow, c.Ct));
        var key = (await c.Tx.QueryAsync("select origin, name, scopes from connected_apps where id = $1 and key_hash is not null and revoked_at is null", r => (Origin: r.GetString(0), Name: r.GetString(1), Scopes: r.GetFieldValue<string[]>(2)), c.Ct, c.In.KeyId)).FirstOrDefault();
        if (key.Origin is null || !key.Scopes.Contains(LinkRules.Install) || !LinkRules.InstallAllowed(key.Origin, config.DockerOrigin)) return DoorAnswer<LinkStateDone>.No(new DoorRefusal(401, "unauthorized", "The key is not valid."));
        var host = StoreRules.AddressHost(c.In.Origin);
        if (host is null || c.In.Origin!.Trim().TrimEnd('/').ToLowerInvariant() != StoreRules.OriginOf(host)) return DoorAnswer<LinkStateDone>.No(new DoorRefusal(400, "bad_origin", "origin is missing or not an https origin with a full host name."));
        var origin = StoreRules.OriginOf(host)!;

        // parallel calls of one key wait for each other here, so none passes the limit together
        await c.Tx.QueryAsync("select 1 from (select pg_advisory_xact_lock(hashtextextended($1, 0))) x", r => r.GetInt32(0), c.Ct, "store.door.state:" + c.In.KeyId.ToString("N"));
        var used = (await c.Tx.QueryAsync("select count(*)::int from account_audit where event = $1 and at > $2 and detail like $3", r => r.GetInt32(0), c.Ct, Event, clock.GetUtcNow() - TimeSpan.FromHours(1), $"key={c.In.KeyId:N} %"))[0];
        if (used >= StorePaths.StatesPerHour) return DoorAnswer<LinkStateDone>.No(new DoorRefusal(429, "too_many", "Too many questions, slow down.", 60));

        // own: a link of the store that a key at the docker app's address installed
        var found = await c.Tx.QueryAsync("""
            select l.app_id, a.scopes from connected_apps a
              join app_links l on l.connected_app_id = a.id and l.by_store
              join connected_apps i on i.id = l.installed_by
            where lower(a.origin) = lower($1) and a.key_hash is not null and a.revoked_at is null and lower(i.origin) = lower($2)
            """, r => (App: r.TextOrNull(0), Scopes: r.GetFieldValue<string[]>(1)), c.Ct, origin, key.Origin);
        await audit.AddAsync(c.Tx, key.Name, Event, c.Client.Address, $"key={c.In.KeyId:N} origin={origin} linked={(found.Count > 0 ? "yes" : "no")}", c.Ct);
        return DoorAnswer<LinkStateDone>.Yes(found.Count == 0 ? new LinkStateDone(false, null, []) : new LinkStateDone(true, found[0].App, found[0].Scopes));
    }
}

using Base.Accounts;
using Base.Core;
using Base.Data;
using Base.Service;
using JulOS.Hub;
using JulOS.Links;
using JulOS.Notify;
using JulOS.Tools;

namespace JulOS.Store;

/// <summary>What both services of the foreign door ask first and the same way: who the key is (the docker app's, checked again), the limit of calls an hour, and the line of the history. Never a secret in a line.</summary>
internal static class ForeignGate
{
    public const string Event = "store.door.client";

    public static DoorAnswer<T> No<T>(int status, string code, string message, int? retry = null) where T : class => DoorAnswer<T>.No(new DoorRefusal(status, code, message, retry));

    /// <summary>The name of the key when it is a live link that holds <c>install</c> at the docker app's address right now, else null (a 401).</summary>
    public static async ValueTask<string?> KeyNameAsync(SqlTx tx, Guid keyId, string? dockerOrigin, CancellationToken ct)
    {
        var key = (await tx.QueryAsync("select origin, name, scopes from connected_apps where id = $1 and key_hash is not null and revoked_at is null", r => (Origin: r.GetString(0), Name: r.GetString(1), Scopes: r.GetFieldValue<string[]>(2)), ct, keyId)).FirstOrDefault();
        return key.Origin is null || !key.Scopes.Contains(LinkRules.Install) || !LinkRules.InstallAllowed(key.Origin, dockerOrigin) ? null : key.Name;
    }

    /// <summary>The one boolean of a statement (<c>select exists (...)</c>).</summary>
    public static async ValueTask<bool> ExistsAsync(SqlTx tx, string sql, CancellationToken ct, params object?[] args) => (await tx.QueryAsync(sql, r => r.GetBoolean(0), ct, args))[0];

    /// <summary>The count of the lines of this key in the last hour, under a lock of the key, so parallel calls cannot pass the limit together (as at the door for codes). True when the key is over its <see cref="StorePaths.ClientsPerHour"/>.</summary>
    public static async ValueTask<bool> OverLimitAsync(SqlTx tx, Guid keyId, DateTimeOffset now, CancellationToken ct)
    {
        await tx.QueryAsync("select 1 from (select pg_advisory_xact_lock(hashtextextended($1, 0))) x", r => r.GetInt32(0), ct, Event + ":" + keyId.ToString("N"));
        var used = (await tx.QueryAsync("select count(*)::int from account_audit where event = $1 and at > $2 and detail like $3", r => r.GetInt32(0), ct, Event, now - TimeSpan.FromHours(1), $"key={keyId:N} %"))[0];
        return used >= StorePaths.ClientsPerHour;
    }
}

/// <summary>
/// The docker app registers the standard sign-in client of a foreign app (<c>POST /api/store/v1/oidc-client</c>, decision 129, docs/STORE-LINK.md): an app of another platform that the docker app installs from its catalog. JulOS reads the catalog itself: the app must be in it
/// (<c>not_in_catalog</c>) and marked <c>foreign</c> (<c>not_foreign</c>: a base app is linked by <c>link-code</c>, never here). The origin is https with a full host name and lies under the same parent as the docker app's host, the stack's own address rule (<c>bad_origin</c>), is never
/// JulOS's, the AI app's, the site's or the docker app's (<c>own_origin</c>) and never the address of a live link, of another foreign app or of any other client's sign-in addresses (<c>taken_origin</c>). The client is made by <see cref="StandardClients.UpsertAsync"/> with the default
/// roles and RS256; its secret and its notify token are in this answer and nowhere else: a repeat call for the same app answers null for both (the docker app keeps what it stored), unless it asks to <c>rotate</c>. A new secret from any other way (the centre's page) makes the old notify token
/// worthless. At most <see cref="StorePaths.ClientsPerHour"/> calls an hour for one key, one line of the history per call (<c>store.door.client</c>: key, app, origin and the outcome; never a secret).
/// </summary>
[NoTool("a door of the sign-in centre for the docker app, never a tool (TOOL-04)")]
public sealed class IssueForeignClient(AuditStore audit, TimeProvider clock, ToolSettings tools) : Service<ForeignAsk, DoorAnswer<ForeignDone>>
{
    public override ServiceInfo Info => ServiceInfo.Door(Op.Write) with { Secret = true };

    public const string DefaultCallback = "/signin-oidc", DefaultSignedOut = "/signout-callback-oidc", DefaultBackchannel = "/backchannel-logout";

    private static DoorAnswer<ForeignDone> No(int status, string code, string message, int? retry = null) => ForeignGate.No<ForeignDone>(status, code, message, retry);

    /// <summary>A path of the body: absent is the default, an empty text is none (null), anything else must be a path (a bad one is <see cref="Bad"/>).</summary>
    private static (string? Path, bool Bad) PathOf(string? given, string fallback) =>
        given is null ? (fallback, false) : given.Length == 0 ? (null, false) : StandardClients.PathProblem(given) ? (null, true) : (given, false);

    protected override async ValueTask<Result<DoorAnswer<ForeignDone>>> Run(Call<ForeignAsk> c)
    {
        var now = clock.GetUtcNow();
        var config = StoreSettings.Parse(await c.Tx.QueryAsync(StoreSettings.ConfigSql, StoreSettings.ReadRow, c.Ct));
        if (await ForeignGate.KeyNameAsync(c.Tx, c.In.KeyId, config.DockerOrigin, c.Ct) is not { } keyName) return No(401, "unauthorized", "The key is not valid.");

        // the limit comes first and counts EVERY call of the key that gets this far, a wrong body too (a line of the history each, with nothing of the body in it): a key cannot try bodies without end
        string app = "-", origin = "-";
        async ValueTask<DoorAnswer<ForeignDone>> Refuse(int status, string code, string message, int? retry = null)
        {
            await audit.AddAsync(c.Tx, keyName, ForeignGate.Event, c.Client.Address, $"key={c.In.KeyId:N} app={app} origin={origin} refused={code}", c.Ct);
            return No(status, code, message, retry);
        }
        if (await ForeignGate.OverLimitAsync(c.Tx, c.In.KeyId, now, c.Ct)) return No(429, "too_many", "Too many calls, slow down.", 60);

        if (c.In.Bad is { } bad) return await Refuse(bad.Status, bad.Code, bad.Message);
        if (StoreRules.ClientIdOf(c.In.App) is not { } slug) return await Refuse(400, "bad_request", "app is missing or not an app id of 2 to 40 characters.");
        app = slug;
        var host = StoreRules.AddressHost(c.In.Origin);
        var shaped = host is null ? null : StoreRules.OriginOf(host);
        if (shaped is null || c.In.Origin!.Trim().TrimEnd('/').ToLowerInvariant() != shaped) return await Refuse(400, "bad_origin", "origin is missing or not an https origin with a full host name.");
        origin = shaped;
        var dockerHost = config.DockerOrigin is { } d && Uri.TryCreate(d, UriKind.Absolute, out var du) ? du.Host : null;
        if (!StoreRules.UnderParent(host!, dockerHost)) return await Refuse(400, "bad_origin", "origin is not a host under the same parent as the docker app's address.");
        var (callback, badCallback) = PathOf(c.In.Callback, DefaultCallback);
        var (signedOut, badSignedOut) = PathOf(c.In.SignedOut, DefaultSignedOut);
        var (back, badBack) = PathOf(c.In.Backchannel, DefaultBackchannel);
        if (badCallback || badSignedOut || badBack || callback is null) return await Refuse(400, "bad_request", "callback, signedOut and backchannel are paths that start with a slash; only signedOut and backchannel may be empty.");

        if (config.Issuer is not { } centre || ConnectRules.OriginOf(centre) is not { } hub) return await Refuse(409, "install_off", "The sign-in centre of JulOS has no address yet.");

        // the catalog was read by the door, before this lock and this transaction
        if (c.In.Look is not { Failed: false } look) return await Refuse(503, "install_off", "JulOS cannot read the catalog of the docker app.");
        if (look.Entry is not { } entry) return await Refuse(404, "not_in_catalog", "The catalog does not have an app by this id.");
        if (!entry.Foreign) return await Refuse(409, "not_foreign", "This is for foreign apps only; an app of the family is linked with link-code.");

        var site = (await c.Tx.QueryAsync("select value #>> '{}' from instance_settings where key = 'site.address'", r => r.GetString(0), c.Ct)).FirstOrDefault();
        if (LinkRules.OwnOrigin(origin, centre, await tools.AiOriginAsync(c.Ct), site) || string.Equals(config.DockerOrigin, origin, StringComparison.OrdinalIgnoreCase)) return await Refuse(409, "own_origin", "That address is JulOS's own, the AI app's or the docker app's.");

        var mine = (await c.Tx.QueryAsync("select f.oidc_app_id, a.name, a.id_token_signed_response_alg, f.origin from foreign_clients f join oidc_apps a on a.id = f.oidc_app_id where f.app = $1", r => (Id: r.GetGuid(0), Name: r.GetString(1), Alg: r.GetString(2), Origin: r.GetString(3)), c.Ct, app)).Cast<(Guid Id, string Name, string Alg, string Origin)?>().FirstOrDefault();
        if (mine is null && await ForeignGate.ExistsAsync(c.Tx, "select exists (select 1 from oidc_apps where client_id = $1)", c.Ct, slug)) return await Refuse(409, "taken_app", "A client with this id exists that this door did not make.");
        // a client that has an address keeps it: another origin on a plain repeat call is refused, a new address is the owner's decision (rotate) because the people's sessions and the secret belong to the old one
        var moves = mine is { } m0 && !string.Equals(m0.Origin, origin, StringComparison.Ordinal);
        if (moves && !c.In.Rotate) return await Refuse(409, "origin_changed", "This app has another address already; send rotate to move it (its people's sessions end).");
        var self = mine?.Id;
        // an address is taken by a live link, by another foreign app, or by any other client's sign-in addresses (a base app's too)
        if (await ForeignGate.ExistsAsync(c.Tx, """
            select exists (select 1 from connected_apps where lower(origin) = $1 and key_hash is not null and revoked_at is null)
                or exists (select 1 from foreign_clients where origin = $1 and app <> $2)
                or exists (select 1 from oidc_apps a where ($3::uuid is null or a.id <> $3) and exists (select 1 from unnest(a.redirect_uris || a.post_logout_uris || array[a.backchannel_uri]) u where lower(u) = $1 or lower(u) like $1 || '/%'))
            """, c.Ct, origin, app, self)) return await Refuse(409, "taken_origin", "That address is used by another app.");

        var label = ConnectRules.NameProblem(entry.Label) is null ? entry.Label : entry.Id;
        if (label.Length > AppRules.MaxName) label = label[..AppRules.MaxName];
        var paths = new StandardPaths(callback, signedOut, back);
        var rotate = c.In.Rotate && mine is not null;
        var made = await StandardClients.UpsertAsync(c.Tx, slug, origin, paths, name: mine?.Name ?? label, alg: mine?.Alg ?? IssuerTokens.RsAlg, rotateSecret: rotate, backchannelPrivate: true, at: now, ct: c.Ct);
        if (!made.Ok && made.Error!.Code == "hub.name_taken" && mine is null) made = await StandardClients.UpsertAsync(c.Tx, slug, origin, paths, name: slug, rotateSecret: false, backchannelPrivate: true, at: now, ct: c.Ct);
        if (!made.Ok)
            return made.Error!.Code switch
            {
                "hub.origin" or "hub.address" => await Refuse(400, "bad_origin", "The address cannot be used for a client."),
                "hub.name_taken" => await Refuse(409, "taken_app", "The name of the app is in use."),
                "hub.slug_taken" => await Refuse(409, "taken_app", "A client with this id exists that this door did not make."),
                _ => await Refuse(400, "bad_request", "The client cannot be made from this."),
            };
        var client = made.Value;
        if (moves)
        {
            // the old sessions, access tokens and refresh tokens belong to the old address
            await AppRegistry.EndSessionsAsync(c.Tx, client.Id, null, "origin_changed", now, c.Ct);
            await c.Tx.ExecAsync("delete from oidc_tokens where app_id = $1", c.Ct, client.Id);
        }

        string? notifyToken = null;
        if (client.Created || rotate)
        {
            notifyToken = IssuerRules.NewSecret();
            var version = (await c.Tx.QueryAsync("select secret_changed_at from oidc_apps where id = $1", r => r.GetFieldValue<DateTimeOffset>(0), c.Ct, client.Id))[0];
            if (client.Created) await c.Tx.ExecAsync("insert into foreign_clients (oidc_app_id, app, origin, callback, signed_out, backchannel, notify_hash, secret_version, created_at) values ($1, $2, $3, $4, $5, $6, $7, $8, $9)", c.Ct, client.Id, app, origin, callback, signedOut, back, IssuerRules.Hash(notifyToken), version, now);
            else await c.Tx.ExecAsync("update foreign_clients set origin = $2, callback = $3, signed_out = $4, backchannel = $5, notify_hash = $6, secret_version = $7 where oidc_app_id = $1", c.Ct, client.Id, origin, callback, signedOut, back, IssuerRules.Hash(notifyToken), version);
        }
        else await c.Tx.ExecAsync("update foreign_clients set origin = $2, callback = $3, signed_out = $4, backchannel = $5 where oidc_app_id = $1", c.Ct, client.Id, origin, callback, signedOut, back);

        await audit.AddAsync(c.Tx, keyName, ForeignGate.Event, c.Client.Address, $"key={c.In.KeyId:N} app={app} origin={origin} {(client.Created ? "created" : moves ? "moved" : rotate ? "rotated" : "kept")}", c.Ct);
        return DoorAnswer<ForeignDone>.Yes(new ForeignDone(centre, config.HubInner, client.ClientId, client.Secret, hub + NotifyPaths.Foreign, notifyToken));
    }
}

/// <summary>
/// The docker app removes the client of a foreign app (<c>DELETE /api/store/v1/oidc-client?app=</c>, decision 129): <see cref="StandardClients.RemoveAsync"/> with everything that hangs on it (its people's sessions, access and refresh tokens, queued logouts: they go with the client, the app is
/// being removed and nobody is left to hear them), and with it the foreign row, so its notify token is gone. Only a client this door made is removed (a standard client of another way with the same id is not touched). Idempotent: a repeat call answers <c>removed: false</c>. The same key,
/// limit and history as <see cref="IssueForeignClient"/>.
/// </summary>
[NoTool("a door of the sign-in centre for the docker app, never a tool (TOOL-04)")]
public sealed class RemoveForeignClient(AuditStore audit, TimeProvider clock) : Service<ForeignRemoveAsk, DoorAnswer<ForeignRemoved>>
{
    public override ServiceInfo Info => ServiceInfo.Door(Op.Write);

    protected override async ValueTask<Result<DoorAnswer<ForeignRemoved>>> Run(Call<ForeignRemoveAsk> c)
    {
        var config = StoreSettings.Parse(await c.Tx.QueryAsync(StoreSettings.ConfigSql, StoreSettings.ReadRow, c.Ct));
        if (await ForeignGate.KeyNameAsync(c.Tx, c.In.KeyId, config.DockerOrigin, c.Ct) is not { } keyName) return ForeignGate.No<ForeignRemoved>(401, "unauthorized", "The key is not valid.");
        if (await ForeignGate.OverLimitAsync(c.Tx, c.In.KeyId, clock.GetUtcNow(), c.Ct)) return ForeignGate.No<ForeignRemoved>(429, "too_many", "Too many calls, slow down.", 60);
        if (StoreRules.ClientIdOf(c.In.App) is not { } app)
        {
            await audit.AddAsync(c.Tx, keyName, ForeignGate.Event, c.Client.Address, $"key={c.In.KeyId:N} app=- refused=bad_request", c.Ct);          // a wrong call counts too, with nothing of it in the line
            return ForeignGate.No<ForeignRemoved>(400, "bad_request", "app is missing or not an app id of 2 to 40 characters.");
        }

        var removed = await ForeignGate.ExistsAsync(c.Tx, "select exists (select 1 from foreign_clients where app = $1)", c.Ct, app) && await StandardClients.RemoveAsync(c.Tx, app, c.Ct);
        await audit.AddAsync(c.Tx, keyName, ForeignGate.Event, c.Client.Address, $"key={c.In.KeyId:N} app={app} {(removed ? "removed" : "none")}", c.Ct);
        return DoorAnswer<ForeignRemoved>.Yes(new ForeignRemoved(removed));
    }
}

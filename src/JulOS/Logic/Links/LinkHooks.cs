using System.Runtime.CompilerServices;
using System.Text.Json.Nodes;
using Base.Accounts;
using Base.Data;
using JulOS.Hub;
using JulOS.Store;
using JulOS.Tools;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;

namespace JulOS.Links;

/// <summary>
/// What JulOS does when an app is connected, changed or installed (the hooks of <see cref="ConnectOptions"/>, decisions 405 and 406 of the base, docs/ON-BASE.md step 4, decisions 32 to 36 of JulOS): all of it INSIDE the transaction of the base's grant, so a key and what JulOS
/// made for it can never differ, and a throw undoes the whole exchange. <see cref="OnGranted"/> makes or renews the sign-in client (<see cref="LinkStore.EnsureClientAsync"/>, the same code as the owner's own page of an app) and the entry at the AI app, writes the link and gives
/// the answer its <c>signin</c> and <c>ai</c> objects; <see cref="OnChanged"/> takes away what a right that ended stood for; <see cref="Install"/> checks and spends an install code (<see cref="InstallCodes"/>) and says what it stands for. Nothing here writes a key, a secret or a
/// code to a log or a history line.
/// </summary>
public sealed class LinkHooks(JulOS.Desktop.DeskMemory desk)
{
    private IServiceProvider _services = null!;

    /// <summary>The definition of the app is made before the services exist; the host hands them over once they do (the services are singletons).</summary>
    public void Bind(IServiceProvider services) => _services = services;

    /// <summary>
    /// The owner-only rights an exchange ADDED to the app (<see cref="LinkRules.OwnerOnly"/>), noted by <see cref="ChangedAsync"/> for the transaction of that exchange and read by <see cref="GrantedAsync"/> right after (the base calls the one, then the other, with the same
    /// transaction object): a reconnect that only keeps a right the app already held is not a grant of it. Weak by the transaction, so nothing outlives it.
    /// </summary>
    private readonly ConditionalWeakTable<SqlTx, string[]> _added = new();

    private T Get<T>() where T : notnull => _services.GetRequiredService<T>();

    /// <summary>The hooks in the shape <see cref="ConnectOptions"/> takes them.</summary>
    public ConnectOptions Options() => new()
    {
        Scopes = LinkRules.Scopes,
        Extras = ConnectExtra.Signin,
        CheckExtras = LinkRules.CheckExtras,
        OnGranted = GrantedAsync,
        OnChanged = ChangedAsync,
        Install = InstallAsync,
        CannotGive = CannotGiveAsync,
    };

    /// <summary>
    /// What cannot be given now (base decision 1057): <c>ai</c> while no AI app is connected, <c>signin</c> while the centre has no address. Told by what JulOS has stored, never by a call (an AI app that is only not reachable right now is connected), and nothing is written.
    /// The base leaves such a right out, names it to the person and to the app, and gives the rest; a right the key holds already stays, and <see cref="GrantedAsync"/> leaves out what it cannot make for it.
    /// </summary>
    private async ValueTask<ConnectUnavailable?> CannotGiveAsync(string scope, string origin, CancellationToken ct) => scope switch
    {
        LinkRules.Ai => await Get<IAiEntries>().BaseAsync(ct) is null ? ConnectUnavailable.NoAi : null,
        LinkRules.SignIn => await Get<IssuerSettings>().GetAsync(ct) is null ? ConnectUnavailable.NoAddress : null,
        _ => null,
    };

    // ---- the grant ----

    private async ValueTask<IReadOnlyDictionary<string, JsonNode?>?> GrantedAsync(SqlTx tx, ConnectGrant g, CancellationToken ct)
    {
        desk.Poke();          // the desk's memory of the apps reads again a moment after this exchange has committed (a throw undoes it: the same list again)
        var now = Get<TimeProvider>().GetUtcNow();
        var app = g.App;
        // the right install belongs to the docker app's address alone, whatever way the key came (consent, install code, own key): at another address the whole exchange is undone and no key is made (decision 119)
        if (app.Scopes.Contains(LinkRules.Install) && !LinkRules.InstallAllowed(app.Origin, StoreSettings.Parse(await tx.QueryAsync(StoreSettings.ConfigSql, StoreSettings.ReadRow, ct)).DockerOrigin))
            throw new InvalidOperationException("The right install is the docker app's own: it is given to its address alone.");
        // a consent from an app whose base is too old is refused, and the exchange undone (the base's door has no other way out of this hook: the app is told server_error and the code stays unused). An about that is not reachable lets it through: a fresh install links at its first start (decision 125)
        if (g.Via == ConnectGrant.Consent && BaseVersions.TooOld(await Get<JulOS.Desktop.AboutClient>().BaseVersionAsync(app.Origin, ct))) throw new BaseTooOldException();
        var link = await LinkStore.FindAsync(tx, app.Id, ct);
        var code = g.Via == ConnectGrant.Install ? await InstallCodes.SpentNowAsync(tx, ct) : null;
        if (g.Via == ConnectGrant.Install && code is null) throw new InvalidOperationException("An install without a code.");
        // the strong rights and the AI entry are the owner's to give: an administrator who is not the owner may connect an app and give it every other right (decision 123)
        if (g.Via == ConnectGrant.Consent && _added.TryGetValue(tx, out var strong) && strong.Length > 0 && (g.GrantedBy is not { } granter || !await AppRegistry.IsOwnerAsync(tx, granter, ct)))
            throw new InvalidOperationException("Only the owner of the centre gives an app the rights " + string.Join(", ", strong) + ".");
        // only the owner of the centre makes sign-in clients: an administrator who is not the owner may connect an app, but not give it a way in to the people's accounts (decision 18)
        if (g.Via == ConnectGrant.Consent && app.Scopes.Contains(LinkRules.SignIn) && g.Extras.ContainsKey(ConnectExtra.SigninRedirect.Name) && (g.GrantedBy is not { } by || !await AppRegistry.IsOwnerAsync(tx, by, ct)))
            throw new InvalidOperationException("Only the owner of the centre lets an app sign people in.");

        var answer = new Dictionary<string, JsonNode?>();
        var oidc = link?.OidcAppId;
        List<string> leftOut = [];          // held rights of a reconnect that cannot be made now
        if (app.Scopes.Contains(LinkRules.SignIn) && g.Extras.ContainsKey(ConnectExtra.SigninRedirect.Name))
        {
            if (await IssuerAddress.ReadAsync(tx, ct) is not { } issuer) leftOut.Add(LinkRules.SignIn);          // the client of before stays as it is
            else
            {
                var client = await LinkStore.EnsureClientAsync(tx, app, oidc, g.Extras, now, ct);
                oidc = client.AppId;
                answer["signin"] = new JsonObject { ["issuer"] = issuer, ["clientId"] = client.ClientId, ["clientSecret"] = client.Secret };
            }
        }
        var remote = link?.AiRemoteId;
        var entries = Get<IAiEntries>();
        Guid? made = null;          // an entry made at the AI app by THIS grant: a rollback cannot take it back, so it is guarded (LVN-01)
        try
        {
            var aiBase = app.Scopes.Contains(LinkRules.Ai) ? await entries.BaseAsync(ct) : null;
            if (app.Scopes.Contains(LinkRules.Ai) && aiBase is null) leftOut.Add(LinkRules.Ai);          // no half entry: the entry of before (if any) stays as it is
            else if (aiBase is not null)
            {
                if (g.KeyMade || remote is null)
                {
                    // a new entry first (a failure leaves the old one). The old one is not removed here: it goes to the pending list inside this transaction, so it is removed only when the grant committed (and the new entry is renamed then);
                    // the new one is marked apart before anything else can fail, and the mark is deleted inside this transaction
                    var old = remote;
                    var entry = await entries.CreateAsync(old is null ? LinkRules.Names(app.Name, app.Origin) : [LinkRules.RenewalName(app.Name, Guid.NewGuid().ToString("N")[..6])], ct);
                    made = entry.Id;
                    await Get<AiEntryMarks>().MarkAsync(entry.Id, CancellationToken.None);
                    if (old is { } gone) await AiPending.AddAsync(tx, gone, ct, entry.Id, app.Name);
                    remote = entry.Id;
                    answer["ai"] = new JsonObject { ["base"] = entry.Base, ["key"] = entry.Key };
                }
                else answer["ai"] = new JsonObject { ["base"] = aiBase, ["keyKept"] = true };
            }
            else if (remote is { } leftOver) { await AiPending.AddAsync(tx, leftOver, ct); remote = null; }          // removed after the commit: the link and the entry cannot part

            // the install of the AI app by the store makes it THE AI app, in this very transaction (decision 113): only a code of the store carries the right, and a consent never makes it
            if (g.Via == ConnectGrant.Install && code is { ByStore: true } && app.Scopes.Contains(LinkRules.AiHost)) await SetAiOriginAsync(tx, app, ct);

            var generation = await LinkStore.SaveAsync(tx, app, oidc, code?.IssuedBy, remote, now, ct, code?.ByStore ?? false);
            if (code is not null) await InstallCodes.NoteLinkAsync(tx, code.Hash, app.Id, generation, ct);
            // the store linked the app at the address it runs at: an older link of the same app id at ANOTHER address (it ran at ai-2 before) ends the way an uninstall's does (the sign-in client is blocked, the sessions and the entry at the AI app end)
            if (g.Via == ConnectGrant.Install && code is { ByStore: true } && app.ClientId is { } movedId)
                foreach (var old in await LinkStore.OthersOfAppAsync(tx, movedId, app.Id, ct))
                    if (await RevokeAsync(tx, old.Id, ct)) await Get<AuditStore>().AddAsync(tx, "(connect)", "connect.revoke", null, $"{old.Name} ({old.Origin}), replaced by the store's link at {app.Origin}", ct);
            if (leftOut.Count > 0) await Get<AuditStore>().AddAsync(tx, "(connect)", "connect.left_out", null, $"{app.Name} ({app.Origin}) rights={string.Join(',', leftOut)}", ct);
            if (made is { } mine) await AiPending.RemoveAsync(tx, mine, ct);          // the mark goes with the commit; without a commit it stays and the worker removes the entry
        }
        catch
        {
            if (made is { } orphan)
            {
                try { await entries.DeleteAsync(orphan, CancellationToken.None); await Get<AiEntryMarks>().ClearAsync(orphan, CancellationToken.None); }
                catch (Exception e) when (e is AiEntryException or NpgsqlException) { /* the mark stays: the worker removes the entry */ }
            }
            throw;
        }
        return answer.Count == 0 ? null : answer;
    }

    private ValueTask SetAiOriginAsync(SqlTx tx, ConnectedApp app, CancellationToken ct) => LinkStore.SetAiOriginAsync(tx, Get<AuditStore>(), app.Origin, "by the store install", ct);

    // ---- what a right that ended stood for ----

    private async ValueTask ChangedAsync(SqlTx tx, ConnectedApp app, IReadOnlyList<string> before, IReadOnlyList<string> after, CancellationToken ct)
    {
        desk.Poke();
        var now = Get<TimeProvider>().GetUtcNow();
        _added.AddOrUpdate(tx, [.. after.Except(before).Where(LinkRules.IsOwnerOnly)]);
        var lost = before.Except(after).ToArray();
        if (after.Count == 0) await InstallCodes.DeleteUnusedOfAsync(tx, app.Id, ct);          // the codes of an issuer die with its rights
        if (lost.Length == 0) return;
        if (await LinkStore.FindAsync(tx, app.Id, ct) is not { } link) return;
        await LinkStore.WithdrawAsync(tx, link, lost.Contains(LinkRules.SignIn), lost.Contains(LinkRules.Tools), now, ct);
        if (lost.Contains(LinkRules.Ai) && link.AiRemoteId is { } remote)
        {
            await RemoveEntryAsync(tx, remote, ct);
            await LinkStore.ClearAiAsync(tx, app.Id, ct);
        }
    }

    /// <summary>Removes an entry at the AI app. When that app does not answer the entry is kept in the list of the pending ones (the worker of the hour tries again) and the link ends all the same: ending must never wait for another server.</summary>
    private async ValueTask RemoveEntryAsync(SqlTx tx, Guid remote, CancellationToken ct)
    {
        try { await Get<IAiEntries>().DeleteAsync(remote, ct); }
        catch (AiEntryException) { await AiPending.AddAsync(tx, remote, ct); }
    }

    // ---- the install exchange ----

    private async ValueTask<ConnectInstallResult> InstallAsync(SqlTx tx, ConnectInstallCall call, CancellationToken ct)
    {
        var now = Get<TimeProvider>().GetUtcNow();
        if (!LinkRules.CodeShape(call.Code)) return ConnectInstallResult.Refused();          // not a code of ours: no line in the history, a guess must not fill it
        var hash = LinkRules.Hash(call.Code);
        if (await InstallCodes.FindAsync(tx, hash, ct) is not { } row) return ConnectInstallResult.Refused();
        var sameOrigin = string.Equals(row.Request.Origin, call.Origin, StringComparison.OrdinalIgnoreCase);
        if (row.UsedAt is not null)
        {
            // a replay: the one who shows the code again proves it by its origin; it takes back what THIS code made, while that is still the link of this generation, and never a newer one (the generation of the link counts up with every connect and install)
            if (sameOrigin && row.ConnectedAppId is { } made && row.LinkGeneration is { } gen && await LinkStore.FindAsync(tx, made, ct) is { } link && link.Generation == gen && await RevokeAsync(tx, made, ct))
                return ConnectInstallResult.Refused(true, "replayed");
            return ConnectInstallResult.Refused(true, "used");
        }
        // the code is used up by this try whatever follows: a wrong origin or a refusal burns it
        if (!await InstallCodes.SpendAsync(tx, hash, now, ct)) return ConnectInstallResult.Refused(true, "used");
        if (row.ExpiresAt <= now) return ConnectInstallResult.Refused(true, "expired");
        if (!sameOrigin) return ConnectInstallResult.Refused(true, "origin");
        if (row.IssuedBy is { } issuer && !await LiveAsync(tx, issuer, ct)) return ConnectInstallResult.Refused(true, "issuer");

        var req = row.Request;
        var centre = await IssuerAddress.ReadAsync(tx, ct);
        var ai = await Get<ToolSettings>().AiOriginAsync(ct);
        var site = await SiteAddress.ReadAsync(tx, ct);
        // the checks of the issue are made again: the world may have changed in the 30 minutes (an install can never take over JulOS, the AI app or this installation's own address)
        // the AI app's own install by the store may sit at the address that is the AI app's already (a second install of it); the right is the store's alone: a code of the owner's hand never carries it
        var aiHost = req.Scopes.Contains(LinkRules.AiHost);
        if (aiHost && !row.ByStore) return ConnectInstallResult.Refused(true, "aihost");
        if (req.Scopes.Contains(LinkRules.Install) && !LinkRules.InstallAllowed(req.Origin, StoreSettings.Parse(await tx.QueryAsync(StoreSettings.ConfigSql, StoreSettings.ReadRow, ct)).DockerOrigin)) return ConnectInstallResult.Refused(true, "install");
        if (LinkRules.OwnOrigin(req.Origin, centre, ai, site, aiHost)) return ConnectInstallResult.Refused(true, "own");
        if (call.Existing is { } existing)
        {
            var existingLink = await LinkStore.FindAsync(tx, existing.Id, ct);
            // a live link is replaced only when the store that made it says so; any other needs the owner's page
            var storeOwns = req.Replace && existingLink is not null && (row.IssuedBy is { } by ? existingLink.InstalledBy == by : row.ByStore && existingLink.ByStore);
            if (!storeOwns) return ConnectInstallResult.Refused(true, "linked");
        }
        // a sign-in without an address of the centre, or the AI without an AI app, is left out by the base (CannotGive) and the rest is installed
        // the app that asks is running, so its about answers; one with a base that is too old is refused with the code of the store's own refusal, and one that does not answer is let through (the base reads it again at its first start)
        if (BaseVersions.TooOld(await Get<JulOS.Desktop.AboutClient>().BaseVersionAsync(call.Origin, ct))) return ConnectInstallResult.Refused(true, "base_too_old");
        await InstallCodes.RememberAsync(tx, hash, ct);          // the grant hook of the base finds the installer by it
        var extras = new Dictionary<string, string>();
        if (req.WantsSignIn)
        {
            extras[ConnectExtra.SigninRedirect.Name] = req.SigninRedirect!;
            if (req.SigninPostLogout is { } post) extras[ConnectExtra.SigninPostLogout.Name] = post;
            extras[ConnectExtra.SigninRoles.Name] = string.Join(',', req.SigninRoles);
        }
        var scopes = req.WantsSignIn || !req.Scopes.Contains(LinkRules.SignIn) ? req.Scopes : [.. req.Scopes.Where(s => s != LinkRules.SignIn)];
        return ConnectInstallResult.Granted(new ConnectInstallGrant(scopes, req.Name, req.AppId, centre is null ? null : ConnectRules.OriginOf(centre), extras));
    }

    private static async ValueTask<bool> LiveAsync(SqlTx tx, Guid appId, CancellationToken ct) =>
        (await tx.QueryAsync("select 1 from connected_apps where id = $1 and key_hash is not null and revoked_at is null", r => r.GetInt32(0), ct, appId)).Count == 1;

    /// <summary>Takes the key of a link back inside the exchange (a replayed code) and ends what the link stood for, as every other end does. False: there was nothing live.</summary>
    private async ValueTask<bool> RevokeAsync(SqlTx tx, Guid connectedAppId, CancellationToken ct)
    {
        var app = await Get<ConnectStore>().RevokeByIdAsync(tx, connectedAppId, ct);          // the base's own step (the lock of the origin, the time), then what the link stood for
        if (app is null) return false;
        await ChangedAsync(tx, app, app.Scopes, [], ct);
        return true;
    }
}

/// <summary>The grant of an app whose base is older than <see cref="LinkRules.MinBaseVersion"/>: thrown inside the exchange so the base undoes it (no key, the code stays unused). Its message is the sentence the owner reads in the log.</summary>
public sealed class BaseTooOldException() : InvalidOperationException($"base_too_old: this app is too old for JulOS (it needs base {LinkRules.MinBaseVersion} or newer).");

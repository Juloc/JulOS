using Base.Accounts;
using Base.Core;
using Base.Data;
using Base.Service;
using JulOS.Hub;
using JulOS.Links;
using JulOS.Store;
using JulOS.Tools;

namespace JulOS.Google;

/// <summary>
/// The owner's page of the Google client: what is stored (the id and whether a secret is there, never the secret), the version, the return addresses the client lists, the ONE return address to enter at Google (JulOS's public address and
/// <c>/outside/google/callback</c>, decision 145) with whether the client lists it, and the apps: every installed app the docker app's catalog says can use Google (<c>hubScopes</c> <c>google</c>), each with whether it has the right, can be given it
/// (a link at the stack's address: <see cref="StoreRules.GrantLink"/> or <see cref="StoreRules.GoogleConsentLink"/>, so the tap never leads to a consent page) or cannot be reached; and every linked app that holds the right already. With no answer of the docker app only those last ones
/// are known. The owner of the centre alone (decision 18). ONE batch of the read connection and one question to the docker app.
/// </summary>
[NoTool("the Google client is the owner's setting and holds a secret, never a tool (TOOL-04)")]
public sealed class ReadGoogleClient(DockerAppClient docker, Desktop.DeskMemory desk) : Service<None, GoogleView>
{
    public override ServiceInfo Info => new(Op.Read, HubPermissions.Centre, Area.Admin);

    protected override async ValueTask<Result<GoogleView>> Run(Call<None> c)
    {
        var batch = c.Sql.Batch();
        var owner = batch.Add(StoreErrors.IsOwnerSql, r => r.GetBoolean(0), c.UserId);
        var row = batch.Add(GoogleStore.Select, GoogleStore.Read);
        var live = batch.Add(StoreStore.LiveLinksSql, r => (App: r.GetString(0), Origin: r.GetString(1), Scopes: r.GetFieldValue<string[]>(2), Id: r.GetGuid(3), ByStore: r.GetBoolean(4)));
        var holding = batch.Add(GoogleStore.AppsWith, r => (Name: r.GetString(0), Origin: r.GetString(1)), LinkRules.Google);
        var config = batch.Add(StoreSettings.ConfigSql, StoreSettings.ReadRow);
        var issuer = batch.Add("select value #>> '{}' from instance_settings where key = $1", r => r.TextOrNull(0), IssuerSettings.Key);
        await batch.RunAsync(c.Ct);
        if (!owner.Items.Single()) return CentreErrors.OwnerOnly;
        var stored = row.Items.FirstOrDefault();
        var listed = stored?.RedirectUris ?? [];
        var address = IssuerRules.CheckIssuer(issuer.Items.FirstOrDefault()).Issuer is { } hub ? GooglePaths.Callback(hub) : null;

        List<GoogleApp> apps = [];
        var away = false;
        List<string> installed = [];
        var settings = StoreSettings.Parse(config.Items);
        var covered = new HashSet<string>(StringComparer.OrdinalIgnoreCase);          // the origins of links an app of the catalog speaks for
        try
        {
            var catalog = await (await docker.OpenAsync(settings, c.Ct)).AppsAsync(c.Ct);
            desk.RememberNames(catalog.Apps);
            installed.AddRange(catalog.Apps.Where(a => a.Installed).Select(a => a.Id));
            foreach (var a in catalog.Apps.Where(a => a.Installed && (a.HubScopes ?? []).Contains(LinkRules.Google)))
            {
                var mine = live.Items.Where(l => l.App == a.Id).ToList();
                var stack = a.Address is { } host ? StoreRules.OriginOf(host) : null;
                var grant = StoreRules.GrantLink(a.Id, mine, stack ?? (a.Id == "caddy" ? StoreRules.OriginFor("caddy", mine.Select(l => l.Origin)) : null), settings.DockerOrigin)
                    ?? StoreRules.GoogleConsentLink(a.Id, mine, stack);          // the same rule as the tap (decision 160)
                var at = mine.FirstOrDefault(l => stack is null || string.Equals(l.Origin, stack, StringComparison.OrdinalIgnoreCase));
                var use = (grant ?? (at.Origin is null ? null : at)) is { } link && link.Scopes.Contains(LinkRules.Google) ? GoogleUse.Uses : grant is not null ? GoogleUse.Missing : GoogleUse.Unreachable;
                var origin = grant?.Origin ?? at.Origin;
                foreach (var l in mine) covered.Add(l.Origin);
                apps.Add(new GoogleApp(a.Id, desk.StoreName(a.Id, c.Caller) ?? a.Label, a.Labels, origin is null ? null : StoreRules.WithPath(ToolRules.OriginOf(origin), a.Path), a.HasIcon, use));
            }
        }
        catch (DockerAppException) { away = true; }
        // an app that holds the right and is not in the list above (the owner connected it by hand, or the docker app is away) uses Google all the same
        apps.AddRange(holding.Items.Where(h => !covered.Contains(h.Origin)).Select(h =>
        {
            var app = live.Items.FirstOrDefault(l => l.Origin == h.Origin).App;
            return new GoogleApp(app, desk.StoreName(app, c.Caller) ?? Desktop.AppNames.Plain(h.Name, h.Origin), null, ToolRules.OriginOf(h.Origin), false, GoogleUse.Uses);
        }));
        return new GoogleView(stored?.ClientId, stored is not null, stored?.Version ?? 0, stored?.UpdatedAt, listed, address, address is not null && GoogleRules.Listed(listed, address),
            [.. apps.OrderBy(a => a.Name, StringComparer.OrdinalIgnoreCase)], away, installed);
    }
}

/// <summary>
/// The owner enters the client: Google's client file pasted, or the id and the secret typed (an empty secret keeps the stored one; a first save needs one), and the return addresses. The secret is sealed by the base's <see cref="SecretBox"/> before any statement and is never shown again.
/// The version grows by one when the id or the secret changes (the apps cache by it), not for an address list alone. A dangerous step (AUTH-15: a secret that lets an app act at Google, and the owner confirms who they are); the owner alone. History: <c>google.saved</c> with the
/// id and the version, never the secret.
/// </summary>
[NoTool("a secret is entered by a person, never by an AI; a step-up guards it.")]
public sealed class SaveGoogleClient(SecretBox box, AuditStore audit, TimeProvider clock, Desktop.DeskMemory desk) : Service<GoogleSaveInput, None>
{
    public const string Purpose = "google.client", Event = "google.saved";

    public override ServiceInfo Info => new(Op.Write, HubPermissions.Centre, Area.Admin) { StepUp = Purpose, Secret = true };

    protected override Error? Validate(GoogleSaveInput input) => GoogleRules.Read(input).Problems is { } p ? new Error(ErrorKind.Invalid, "invalid", "Some fields are not valid.", new Dictionary<string, string>(p)) : null;

    protected override async ValueTask<Result<None>> Run(Call<GoogleSaveInput> c)
    {
        if (!await AppRegistry.IsOwnerAsync(c.Tx, c.UserId, c.Ct)) return CentreErrors.OwnerOnly;
        var read = GoogleRules.Read(c.In);
        var old = await GoogleStore.FindForUpdateAsync(c.Tx, c.Ct);
        var oldSecret = old is null ? null : GoogleStore.Open(box, old);
        var secret = read.Secret ?? (old?.ClientId == read.ClientId ? oldSecret : null);
        if (secret is null) return CentreErrors.Field(GoogleRules.Secret, "required");          // a first save, a new client id, or a stored secret that no longer opens: the person types one (an old secret never pairs with another client)
        desk.Poke();          // "Google trennen" may appear in the settings menu
        var now = clock.GetUtcNow();
        int version;
        if (old is null)
        {
            version = 1;
            await GoogleStore.InsertAsync(c.Tx, box, read.ClientId, secret, read.RedirectUris, now, c.Ct);
        }
        else
        {
            version = old.ClientId != read.ClientId || oldSecret != secret ? old.Version + 1 : old.Version;
            await GoogleStore.UpdateAsync(c.Tx, box, old, read.ClientId, secret, read.RedirectUris, version, now, c.Ct);
        }
        await audit.AddAsync(c.Tx, c.Caller.Name, Event, c.Client.Address, $"client id: {read.ClientId}, version {version}, {read.RedirectUris.Count} return addresses", c.Ct);
        return new None();
    }
}

/// <summary>The owner takes the Google client away: the apps that ask are told "not set" (404) from then on. The same fresh proof as a save (AUTH-15); the owner alone. History: <c>google.removed</c>.</summary>
[NoTool("a secret is the owner's setting, never an AI's; a step-up guards it.")]
public sealed class RemoveGoogleClient(AuditStore audit, Desktop.DeskMemory desk) : Service<None, None>
{
    public const string Purpose = "google.remove", Event = "google.removed";

    public override ServiceInfo Info => new(Op.Write, HubPermissions.Centre, Area.Admin) { StepUp = Purpose };

    protected override async ValueTask<Result<None>> Run(Call<None> c)
    {
        if (!await AppRegistry.IsOwnerAsync(c.Tx, c.UserId, c.Ct)) return CentreErrors.OwnerOnly;
        desk.Poke();          // "Google trennen" leaves the settings menu
        if (await GoogleStore.DeleteAsync(c.Tx, c.Ct) > 0) await audit.AddAsync(c.Tx, c.Caller.Name, Event, c.Client.Address, "the Google client was removed", c.Ct);
        return new None();
    }
}

/// <summary>
/// The door's answer (<see cref="GooglePaths"/>, decision 144): the client for the link whose key passed the check. The check is made again here, inside the transaction: the link is live and holds <c>google</c> (<c>401</c> otherwise: it ended a moment ago). No client stored is
/// <c>404 not_set</c>. Every answered call is ONE line of the history (<c>google.client</c>: the app's name in the actor, its origin, the version or none), never the secret. The secret is opened here and goes into the one answer that holds it: no text of it is made
/// (<see cref="GoogleClientDone.ToString"/>). The limit of calls is the door's.
/// </summary>
[NoTool("a door for connected apps that hands out a secret, never a tool (TOOL-04)")]
public sealed class ReadGoogleForApp(SecretBox box, AuditStore audit) : Service<GoogleAsk, DoorAnswer<GoogleClientDone>>
{
    public const string Event = "google.client";

    public static readonly DoorRefusal Unauthorized = new(401, "unauthorized", "The key is not valid."), NotSet = new(404, "not_set", "No Google client is set in JulOS."), Unreadable = new(503, "unavailable", "The stored client cannot be read.");

    public override ServiceInfo Info => ServiceInfo.Door(Op.Write) with { Secret = true };

    protected override async ValueTask<Result<DoorAnswer<GoogleClientDone>>> Run(Call<GoogleAsk> c)
    {
        var app = (await c.Tx.QueryAsync("select name, origin from connected_apps where id = $1 and key_hash is not null and revoked_at is null and $2 = any(scopes)", r => (Name: r.GetString(0), Origin: r.GetString(1)), c.Ct, c.In.KeyId, LinkRules.Google))
            .Cast<(string Name, string Origin)?>().FirstOrDefault();
        if (app is not { } who) return DoorAnswer<GoogleClientDone>.No(Unauthorized);
        var row = await GoogleStore.FindAsync(c.Tx, c.Ct);
        if (row is null)
        {
            await audit.AddAsync(c.Tx, who.Name, Event, c.Client.Address, $"app={who.Origin} version=none (not set)", c.Ct);
            return DoorAnswer<GoogleClientDone>.No(NotSet);
        }
        if (GoogleStore.Open(box, row) is not { } secret)
        {
            await audit.AddAsync(c.Tx, who.Name, Event, c.Client.Address, $"app={who.Origin} version={row.Version} (unreadable)", c.Ct);
            return DoorAnswer<GoogleClientDone>.No(Unreadable);
        }
        await audit.AddAsync(c.Tx, who.Name, Event, c.Client.Address, $"app={who.Origin} version={row.Version}", c.Ct);
        return DoorAnswer<GoogleClientDone>.Yes(new GoogleClientDone(row.ClientId, secret, row.Version));
    }
}

/// <summary>
/// A linked app registers the start of a connect with the hub's client (<c>POST /api/apps/v1/google-return</c>, decision 145): JulOS keeps the link, its registered origin, the hash of the state and the time for
/// <see cref="GooglePaths.ReturnLife"/> and one use, and answers the ONE address Google must send the browser to. The check of the key is made again inside the transaction (<c>401</c>), then <c>404 not_set</c> (no Google client),
/// <c>503 unavailable</c> (JulOS has no public address: it is never guessed, least of all from the Host header), <c>409 origin</c> (not the registered origin of THIS link, or one that is neither https nor this machine) and
/// <c>409 state</c> (the hash is known already). Old rows are swept on the way. No history line and no log: neither would say more than that a connect began.
/// </summary>
[NoTool("a door for connected apps, never a tool (TOOL-04)")]
public sealed class RegisterGoogleReturn(TimeProvider clock) : Service<GoogleStartAsk, DoorAnswer<GoogleStartDone>>
{
    public static readonly DoorRefusal Unauthorized = new(401, "unauthorized", "The key is not valid."), NotSet = new(404, "not_set", "No Google client is set in JulOS."),
        NoAddress = new(503, "unavailable", "JulOS has no public address."), Origin = new(409, "origin", "The origin is not the registered origin of this link."), State = new(409, "state", "This state is registered already.");

    public override ServiceInfo Info => ServiceInfo.Door(Op.Write);

    protected override async ValueTask<Result<DoorAnswer<GoogleStartDone>>> Run(Call<GoogleStartAsk> c)
    {
        if (await GoogleStore.LinkOriginAsync(c.Tx, c.In.KeyId, LinkRules.Google, c.Ct) is not { } registered) return DoorAnswer<GoogleStartDone>.No(Unauthorized);
        if (!await GoogleStore.IsSetAsync(c.Tx, c.Ct)) return DoorAnswer<GoogleStartDone>.No(NotSet);
        if (await IssuerAddress.ReadAsync(c.Tx, c.Ct) is not { } hub) return DoorAnswer<GoogleStartDone>.No(NoAddress);
        if (!string.Equals(c.In.Origin, registered, StringComparison.Ordinal) || ConnectRules.IssProblem(registered) is not null) return DoorAnswer<GoogleStartDone>.No(Origin);
        var now = clock.GetUtcNow();
        await GoogleStore.SweepReturnsAsync(c.Tx, now, c.Ct);
        if (await GoogleStore.InsertReturnAsync(c.Tx, c.In.StateHash, c.In.KeyId, registered, now, now + GooglePaths.ReturnLife, c.Ct) == 0) return DoorAnswer<GoogleStartDone>.No(State);
        return DoorAnswer<GoogleStartDone>.Yes(new GoogleStartDone(GooglePaths.Callback(hub), (int)GooglePaths.ReturnLife.TotalSeconds));
    }
}

/// <summary>
/// The callback of Google (decision 145): takes the registered start by the hash of the state, once, and says where the browser goes on to: the registered origin of the link, when that link is still alive, holds <c>google</c> and is at that
/// address. Public: the caller is a browser Google sent, with no session; the one-time state is its proof. An unknown, old or used state and a dead link are the same answer (no origin), and the row is gone in every case that found it.
/// </summary>
[NoTool("the return from Google is a browser's, never a tool (TOOL-04)")]
public sealed class TakeGoogleReturn(TimeProvider clock) : Service<GoogleTakeAsk, GoogleTaken>
{
    public override ServiceInfo Info => ServiceInfo.Public(Op.Write);

    protected override async ValueTask<Result<GoogleTaken>> Run(Call<GoogleTakeAsk> c) =>
        new GoogleTaken(await GoogleStore.TakeReturnAsync(c.Tx, c.In.StateHash, LinkRules.Google, clock.GetUtcNow(), c.Ct));
}

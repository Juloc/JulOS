using Base.Accounts;
using Base.Core;
using Base.Data;
using JulOS.Hub;
using JulOS.Tools;

namespace JulOS.Links;

/// <summary>
/// The install code for the start package (<c>deploy/start/get.sh</c>), made by the command <c>install-code</c> (<see cref="StartCodeCommand"/>) on a server that has no owner yet. Like <see cref="Import.ImportAccounts"/> it has no caller and no permission:
/// the person who may run it is the one who may start the container. It does what <see cref="IssueInstallCode"/> does (the same checks of <see cref="LinkRules.CleanInstall"/>, the same one-time code of <see cref="InstallCodes"/>, 30 minutes, one origin), with the
/// rights chosen by the app's id. The settings it needs for the link are set only when they are empty: the address of the centre (<c>hub</c>), for the docker app its own address and the inner address of JulOS. The history gets <c>link.install.issue</c> (never the code).
/// </summary>
public sealed class IssueStartCode(Npgsql.NpgsqlDataSource db, AuditStore audit, TimeProvider clock)
{
    /// <summary>The rights and names of the apps the start package links. An id that is not here gets sign-in and messages only.</summary>
    private static (string Name, string AppId, string[] Scopes) Known(string app) => app switch
    {
        "docker-app" => ("Docker", "docker-app", [LinkRules.SignIn, LinkRules.Notify, LinkRules.Report, LinkRules.Tools, LinkRules.Install]),
        "caddy-app" => ("Caddy", "caddy-app", [LinkRules.SignIn, LinkRules.Notify, LinkRules.Report, LinkRules.Tools]),
        _ => (app, app, [LinkRules.SignIn, LinkRules.Notify, LinkRules.Report]),
    };

    /// <param name="hub">The address of the centre (https origin): set when the setting is empty, and what the app's sign-in comes back to.</param>
    /// <param name="hubInner">The address of JulOS inside the Docker network, for the apps that cannot reach the public one: set when empty.</param>
    public async Task<Result<string>> RunAsync(string app, string origin, string hub, string? hubInner, CancellationToken ct = default)
    {
        var (name, appId, scopes) = Known(app);
        var input = new InstallCodeInput(origin, name, appId, scopes, origin + Base.Web.HubPaths.Callback, origin + Base.Web.HubPaths.SignedOut, Base.Accounts.Roles.Admin);
        var v = new Validator();
        var request = LinkRules.CleanInstall(input, v, dockerOrigin: app == "docker-app" ? origin : null);
        if (v.Error is { } bad) return bad;
        if (IssuerRules.CheckIssuer(hub).Issuer is not { } centre) return CentreErrors.Field("hub", "hub.address");

        await using var tx = await SqlTx.BeginAsync(db, ct);
        // a first-start tool only: once any account exists the owner makes codes on his page (and the right "install" is never given to a later code)
        if ((await tx.QueryAsync("select count(*)::int from users", r => r.GetInt32(0), ct))[0] > 0) return StartErrors.AlreadySetUp;
        var savedHub = await IssuerAddress.ReadAsync(tx, ct);
        if (savedHub is not null && savedHub != centre) return StartErrors.HubDiffers;
        var savedDocker = (await tx.QueryAsync("select value #>> '{}' from instance_settings where key = $1", r => r.GetString(0), ct, Store.StoreSettings.DockerKey)).FirstOrDefault();
        if (app == "docker-app" && savedDocker is not null && savedDocker != origin) return StartErrors.DockerDiffers;
        await SetIfEmpty(tx, IssuerSettings.Key, centre, ct);
        if (app == "docker-app")
        {
            await SetIfEmpty(tx, Store.StoreSettings.DockerKey, origin, ct);
            if (hubInner is not null) await SetIfEmpty(tx, Store.StoreSettings.InnerKey, hubInner, ct);
        }
        var saved = await IssuerAddress.ReadAsync(tx, ct);
        if (LinkRules.OwnOrigin(request.Origin, saved, null, null)) return CentreErrors.Field("origin", "link.own");
        if ((await tx.QueryAsync("select 1 from connected_apps where lower(origin) = lower($1) and key_hash is not null and revoked_at is null", r => r.GetInt32(0), ct, request.Origin)).Count > 0) return LinkErrors.AlreadyLinked;
        var code = LinkRules.NewCode();
        if (!await InstallCodes.IssueAsync(tx, LinkRules.Hash(code), request, null, null, clock.GetUtcNow(), ct)) return LinkErrors.TooMany;
        await audit.AddAsync(tx, "start", "link.install.issue", null, $"{request.Name} ({request.Origin}) scopes={string.Join(",", request.Scopes)}", ct);
        await tx.CommitAsync(ct);
        return code;
    }

    private static ValueTask<int> SetIfEmpty(SqlTx tx, string key, string value, CancellationToken ct) =>
        tx.ExecAsync("insert into instance_settings (key, value) values ($1, to_jsonb($2::text)) on conflict (key) do nothing", ct, key, value);
}

/// <summary>The refusals of the start command. Each code has a text in both languages (I18N-02).</summary>
internal static class StartErrors
{
    public static readonly Error AlreadySetUp = Error.Conflict("already_set_up", "This server has an account already: the install code is made on the page of the owner.");
    public static readonly Error HubDiffers = Error.Conflict("start.hub_differs", "The address of the sign-in centre is saved already and is another one.");
    public static readonly Error DockerDiffers = Error.Conflict("start.docker_differs", "The address of the docker app is saved already and is another one.");
}

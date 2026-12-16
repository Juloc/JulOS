using System.Text.RegularExpressions;
using Base.Accounts;
using Base.Core;
using Base.Data;
using JulOS.Hub;
using JulOS.Links;

namespace JulOS.Setup;

/// <summary>
/// The key for Caddy's one-time setup door (decision 128), kept by the command <c>setup-key</c> (<see cref="SetupKeyCommand"/>) on a server that has no account yet. Like <see cref="IssueStartCode"/> it has no caller and no permission: whoever may start the
/// container may run it. The key is sealed with the base's <see cref="SecretBox"/> exactly as the key of any other app JulOS calls is: a row of <c>app_connections</c> (kind <c>app</c>, bound to the address of Caddy, scope <c>setup</c>), so
/// <see cref="AppConnections"/> opens it and <c>SealedColumns</c> already lists the place. When the owner connects Caddy later, the base keeps this key (the granter says "kept"), which is why Caddy's setup key becomes the installer key of the domain. The history gets
/// <c>setup.key.store</c> (never the key).
/// </summary>
public sealed partial class StoreSetupKey(Npgsql.NpgsqlDataSource db, AppConnectionStore connections, AuditStore audit)
{
    public const string Scope = "setup", AppName = "Caddy", AppId = "caddy-app";

    [GeneratedRegex("^[A-Za-z0-9._~-]{32,200}\\z")] private static partial Regex KeyRx();

    /// <summary>A key as <c>get.sh</c> makes it (hex) or any token of that shape: 32 to 200 letters, digits and <c>._~-</c>.</summary>
    public static bool KeyOk(string? key) => key is not null && KeyRx().IsMatch(key);

    /// <param name="origin">The address Caddy is reached at from outside (https); the key is bound to it, and the connection of the store finds it there.</param>
    /// <param name="inner">The address JulOS calls inside the Docker network (http://caddy-app:8080); the setup door lies there.</param>
    public async Task<Result<bool>> RunAsync(string app, string key, string origin, string inner, CancellationToken ct = default)
    {
        if (app != "caddy") return SetupErrors.UnknownApp;
        if (!KeyOk(key)) return SetupErrors.BadKey;
        if (ConnectRules.OriginOf(origin) is not { } canonical || !canonical.StartsWith("https://", StringComparison.Ordinal)) return CentreErrors.Field("origin", "setup.address");
        if (!Uri.TryCreate(inner, UriKind.Absolute, out var u) || u.Scheme is not ("http" or "https") || u.AbsolutePath != "/" || u.Query.Length > 0 || u.UserInfo.Length > 0) return CentreErrors.Field("inner", "setup.address");
        var baseUrl = ConnectRules.OriginOf(inner)!;

        await using var tx = await SqlTx.BeginAsync(db, ct);
        // a first-start tool only: once any account exists the owner works on his pages
        if ((await tx.QueryAsync("select count(*)::int from users", r => r.GetInt32(0), ct))[0] > 0) return StartErrors.AlreadySetUp;
        if (!await connections.SaveAsync(tx, canonical, ConnectionKind.App, AppName, baseUrl, key, [Scope], AppId, null, null, null, null, null, null, ct)) return SetupErrors.OriginTaken;
        await audit.AddAsync(tx, "start", "setup.key.store", null, $"{AppName} ({canonical})", ct);
        await tx.CommitAsync(ct);
        return true;
    }
}

/// <summary>The refusals of the setup key and of the setup door's client. Each code has a text in both languages (I18N-02): <c>err.setup.&lt;code&gt;</c>.</summary>
internal static class SetupErrors
{
    public static readonly Error UnknownApp = Error.Invalid("setup.unknown_app", "Only the setup key of Caddy exists.");
    public static readonly Error BadKey = Error.Invalid("setup.bad_key", "The key is not of the form the start package makes.");
    public static readonly Error OriginTaken = Error.Conflict("setup.origin_taken", "This address belongs to a connection of another kind.");
}

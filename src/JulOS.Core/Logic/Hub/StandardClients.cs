using Base.Core;
using Base.Data;

namespace JulOS.Hub;

/// <summary>The paths of a standard client at its origin: where the sign-in comes back, where the person lands after signing out (none: the client registers no address after sign-out), and where the back-channel logout token is posted (none: no back-channel logout). Each starts with a slash.</summary>
public sealed record StandardPaths(string Callback, string? SignedOut, string? Backchannel = null);

/// <summary>
/// A standard client after <see cref="StandardClients.UpsertAsync"/>: its client id (the slug), and the secret in the clear, which exists only in this answer (only its hash is stored). <see cref="Secret"/> is null when the client was there before and its secret was kept.
/// </summary>
public sealed record StandardClient(Guid Id, string ClientId, string Name, string? Secret, bool Created);

/// <summary>
/// The clients of the new kind (decision 124, docs/OIDC-CLIENTS.md): an app of another platform that signs in with a standard OIDC client library. The client id is a given slug, there is ONE secret (its hash is stored), the addresses are the app's origin plus a path, the tokens are signed
/// with RS256 unless the caller says ES256. A later door (the store) calls these two methods; there is no page. Both work inside the caller's transaction and never open one (SVC-01); who may call is the caller's decision (the owner of the centre).
/// </summary>
public static class StandardClients
{
    /// <summary>The roles a client has when none are given: the most powerful first.</summary>
    public static readonly string[] DefaultRoles = ["admin", "user"];

    /// <summary>
    /// Makes or changes a standard client. The origin is <c>scheme://host[:port]</c> (https, or http to localhost) and nothing else; the redirect address is origin + callback path, the one address after sign-out is origin + signed-out path, the back-channel address origin + path
    /// or none. A client that exists keeps its secret (the result's <see cref="StandardClient.Secret"/> is null) unless <paramref name="rotateSecret"/> says otherwise; a rotated secret stops the old one and ends the refresh tokens (<see cref="AppRegistry.NewSecretAsync"/>).
    /// A changed algorithm ends the sessions of the client, its refresh tokens and access tokens, so the people sign in again under the new one. <paramref name="roles"/> (most powerful first) are kept when null on an existing client and <see cref="DefaultRoles"/> on a new one. Refused with a code: <c>hub.slug</c>, <c>hub.origin</c>, <c>hub.path</c>, <c>hub.address</c> (an address the centre would not send to), <c>hub.alg</c>,
    /// <c>hub.roles</c>, <c>hub.name_taken</c>, and <c>hub.slug_taken</c> for a slug that is the client id of a base app.
    /// </summary>
    public static async ValueTask<Result<StandardClient>> UpsertAsync(SqlTx tx, string slug, string origin, StandardPaths paths, string? name = null, string[]? roles = null, string alg = IssuerTokens.RsAlg,
        bool rotateSecret = false, bool backchannelPrivate = false, DateTimeOffset? at = null, CancellationToken ct = default)
    {
        var now = at ?? DateTimeOffset.UtcNow;
        if (!IssuerRules.SlugOk(slug)) return Error.Invalid("hub.slug", "The client id: lowercase letters, digits and dashes, 2 to 40.");
        if (!IssuerTokens.AlgOk(alg)) return Error.Invalid("hub.alg", "The signing algorithm is ES256 or RS256.");
        if (OriginProblem(origin) is not null) return Error.Invalid("hub.origin", "The origin is scheme://host[:port], nothing more.");
        origin = origin.TrimEnd('/');
        foreach (var path in new[] { paths.Callback, paths.SignedOut, paths.Backchannel }) if (path is not null && PathProblem(path)) return Error.Invalid("hub.path", "A path starts with a slash and has no query or fragment.");
        var callback = origin + paths.Callback;
        var signedOut = paths.SignedOut is null ? null : origin + paths.SignedOut;
        var back = paths.Backchannel is null ? null : origin + paths.Backchannel;
        if (IssuerRules.UriProblem(callback) is not null || (signedOut is not null && IssuerRules.UriProblem(signedOut) is not null)) return Error.Invalid("hub.address", "The address is not valid.");
        if (back is not null && IssuerRules.BackchannelProblem(back, await IssuerAddress.ReadAsync(tx, ct), backchannelPrivate) is not null) return Error.Invalid("hub.address", "The address is not valid.");

        var cleanRoles = roles;
        if (cleanRoles is not null && (cleanRoles.Length is 0 or > AppRules.MaxRoles || cleanRoles.Any(r => !IssuerRules.RoleOk(r)) || cleanRoles.Distinct().Count() != cleanRoles.Length)) return Error.Invalid("hub.roles", "The roles are not valid.");

        var display = string.IsNullOrWhiteSpace(name) ? slug : name.Trim();
        if (display.Length > AppRules.MaxName) return Error.Invalid("hub.name", "The name is too long.");
        var rows = await tx.QueryAsync("select id, kind, id_token_signed_response_alg from oidc_apps where client_id = $1", r => (Id: r.GetGuid(0), Kind: r.GetString(1), Alg: r.GetString(2)), ct, slug);
        if (rows.Count == 1 && rows[0].Kind != IssuerApp.KindStandard) return Error.Conflict("hub.slug_taken", "This client id belongs to another app.");
        Guid? existing = rows.Count == 1 ? rows[0].Id : null;
        if (await AppRegistry.NameTakenAsync(tx, display, existing, ct)) return Error.Conflict("hub.name_taken", "This name is in use.");

        if (existing is not { } id)
        {
            var secret = IssuerRules.NewSecret();
            var made = (await tx.QueryAsync(
                "insert into oidc_apps (name, client_id, secret_hash, redirect_uris, post_logout_uris, backchannel_uri, roles, created_at, secret_changed_at, backchannel_private, kind, id_token_signed_response_alg) values ($1, $2, $3, $4, $5, $6, $7, $8, $8, $9, 'standard', $10) returning id",
                r => r.GetGuid(0), ct, display, slug, IssuerRules.Hash(secret), new[] { callback }, signedOut is null ? Array.Empty<string>() : new[] { signedOut }, back, cleanRoles ?? DefaultRoles, now, backchannelPrivate, alg))[0];
            return new StandardClient(made, slug, display, secret, Created: true);
        }

        // an existing client: addresses, name, algorithm and roles change; the secret stays unless asked. A role no longer offered loses its people, as at every change of roles (the logout is queued in this transaction)
        await tx.ExecAsync("update oidc_apps set name = $2, redirect_uris = $3, post_logout_uris = $4, backchannel_uri = $5, backchannel_private = $6, id_token_signed_response_alg = $7 where id = $1", ct, id, display, new[] { callback }, signedOut is null ? Array.Empty<string>() : new[] { signedOut }, back, backchannelPrivate, alg);
        if (cleanRoles is not null)
        {
            await tx.ExecAsync("update oidc_apps set roles = $2 where id = $1", ct, id, cleanRoles);
            foreach (var person in await tx.QueryAsync("delete from oidc_roles where app_id = $1 and not (role = any($2)) returning user_id", r => r.GetGuid(0), ct, id, cleanRoles))
                await AppRegistry.EndSessionsAsync(tx, id, person, "role_removed", now, ct);
        }
        // another algorithm: what was signed with the old one is not carried over, so the people sign in again (their sessions in the app end, the refresh tokens and access tokens go)
        if (rows[0].Alg != alg)
        {
            await AppRegistry.EndSessionsAsync(tx, id, null, "alg_changed", now, ct);
            await tx.ExecAsync("delete from oidc_tokens where app_id = $1", ct, id);
        }
        string? newSecret = null;
        if (rotateSecret) newSecret = (await AppRegistry.NewSecretAsync(tx, id, now, ct))?.Secret;
        return new StandardClient(id, slug, display, newSecret, Created: false);
    }

    /// <summary>
    /// Removes a standard client with everything that hangs on it (roles, declaration, codes, tokens, refresh tokens, queued logouts). Gives false when there is no such client or the client id belongs to a base app (those are removed by their own door). The sessions of its people
    /// end without a logout token, as at the deletion of a base app: block it first when they must hear of it.
    /// </summary>
    public static async ValueTask<bool> RemoveAsync(SqlTx tx, string slug, CancellationToken ct = default) =>
        await tx.ExecAsync("delete from oidc_apps where client_id = $1 and kind = 'standard'", ct, slug) == 1;

    /// <summary>The origin of an app is scheme, host and port: no path, no query, no fragment, no user (a trailing slash is allowed). Gives the problem, or null.</summary>
    public static string? OriginProblem(string? origin)
    {
        if (string.IsNullOrWhiteSpace(origin) || origin.Length > 200 || !Uri.TryCreate(origin, UriKind.Absolute, out var uri)) return "not an origin";
        if (uri.AbsolutePath != "/" || uri.Query.Length > 0 || uri.Fragment.Length > 0 || origin.Contains('?') || origin.Contains('#')) return "not an origin";
        return IssuerRules.UriProblem(origin.TrimEnd('/'), allowQuery: false);
    }

    /// <summary>Whether a path of a client is wrong: it starts with one slash and has no query, fragment, wildcard, space or control character (at most 200).</summary>
    public static bool PathProblem(string path) => path.Length is 0 or > 200 || path[0] != '/' || path.StartsWith("//", StringComparison.Ordinal) || path.Any(c => c is '?' or '#' or '*' || char.IsControl(c) || char.IsWhiteSpace(c));
}

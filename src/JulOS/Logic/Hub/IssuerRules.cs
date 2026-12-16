using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;

namespace JulOS.Hub;

/// <summary>
/// The pure rules of the sign-in centre (the OIDC issuer, moved from the old <c>OidcRules</c>): checking the addresses and names of apps, making secrets and ids, PKCE, scopes, the return addresses. No database and no network;
/// the security rules stand here in one place and can be tested directly.
/// </summary>
public static partial class IssuerRules
{
    public const string Openid = "openid", Profile = "profile", Email = "email", Roles = "roles", OfflineAccess = "offline_access";

    /// <summary>The scopes a base app can be given (as always) and the ones a standard client can be given in addition (decision 124).</summary>
    public static readonly string[] BaseScopes = [Openid, Profile];
    public static readonly string[] StandardScopes = [Openid, Profile, Email, Roles, OfflineAccess];

    /// <summary>A code lives 60 seconds at most (RFC 6749 names 10 minutes as the upper limit).</summary>
    public static readonly TimeSpan CodeLifetime = TimeSpan.FromSeconds(60);

    /// <summary>ID token and access token: 5 minutes. The app keeps its own session after that.</summary>
    public static readonly TimeSpan TokenLifetime = TimeSpan.FromMinutes(5);
    public static readonly TimeSpan LogoutTokenLifetime = TimeSpan.FromMinutes(2);
    public const string BackchannelEvent = "http://schemas.openid.net/event/backchannel-logout";

    [GeneratedRegex("^[A-Za-z0-9_-]{43}$")] private static partial Regex ChallengeShape();
    [GeneratedRegex("^[A-Za-z0-9._~-]{43,128}$")] private static partial Regex VerifierShape();
    [GeneratedRegex("^[a-z][a-z0-9_-]{0,31}$")] private static partial Regex RoleShape();
    [GeneratedRegex("^[a-f0-9]{32}$")] private static partial Regex HexIdShape();
    [GeneratedRegex("^[a-z0-9][a-z0-9-]{0,38}[a-z0-9]$")] private static partial Regex SlugShape();
    [GeneratedRegex("^[a-z][a-z0-9_.:-]{0,63}$")] private static partial Regex PermissionShape();

    // ---- ids and secrets ----

    public static string NewClientId() => Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(16));

    /// <summary>The form a client id can have: the 32 hexadecimal characters the centre makes for a base app, or the slug of a standard client.</summary>
    public static bool LooksLikeClientId(string? s) => s is not null && SlugShape().IsMatch(s);

    /// <summary>A slug for a standard client's client id: lowercase letters, digits and dashes, 2 to 40 characters, no dash at either end, and not the shape of a made client id (so no slug can ever be taken for one).</summary>
    public static bool SlugOk(string? s) => s is not null && SlugShape().IsMatch(s) && !HexIdShape().IsMatch(s);

    /// <summary>A permission key of an app's declaration: lowercase, starts with a letter, letters, digits and <c>_ . : -</c>, at most 64 characters.</summary>
    public static bool PermissionOk(string? s) => s is not null && PermissionShape().IsMatch(s);

    /// <summary>The secret of an app: 256 bits of randomness. It is shown once and stored only as a hash.</summary>
    public static string NewSecret() => Base64Url(RandomNumberGenerator.GetBytes(32));

    /// <summary>The hash of secrets and codes. SHA-256 is enough: the values are 256 bits of randomness, there is no dictionary.</summary>
    public static string Hash(string value) => Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(value)));

    /// <summary>Comparison in constant time (both sides are hash texts of the same length).</summary>
    public static bool SecretMatches(string? secret, string storedHash)
    {
        var given = Encoding.ASCII.GetBytes(Hash(secret ?? ""));
        var stored = Encoding.ASCII.GetBytes(storedHash);
        return given.Length == stored.Length && CryptographicOperations.FixedTimeEquals(given, stored);
    }

    public static string NewCode() => Base64Url(RandomNumberGenerator.GetBytes(32));
    public static string NewSid() => Base64Url(RandomNumberGenerator.GetBytes(18));
    public static string NewJti() => Base64Url(RandomNumberGenerator.GetBytes(16));

    public static string Base64Url(byte[] bytes) => Convert.ToBase64String(bytes).TrimEnd('=').Replace('+', '-').Replace('/', '_');

    // ---- PKCE (RFC 7636), S256 only ----

    public static bool ChallengeOk(string? challenge) => challenge is not null && ChallengeShape().IsMatch(challenge);

    public static string S256(string verifier) => Base64Url(SHA256.HashData(Encoding.ASCII.GetBytes(verifier)));

    /// <summary>Does the verifier belong to the challenge? Shape checked, comparison in constant time.</summary>
    public static bool VerifierMatches(string? verifier, string challenge)
    {
        if (verifier is null || !VerifierShape().IsMatch(verifier)) return false;
        var a = Encoding.ASCII.GetBytes(S256(verifier));
        var b = Encoding.ASCII.GetBytes(challenge);
        return a.Length == b.Length && CryptographicOperations.FixedTimeEquals(a, b);
    }

    // ---- input from outside ----

    /// <summary>state and nonce: text without control characters, at most 512 characters.</summary>
    public static bool OpaqueOk(string? s) => s is { Length: > 0 and <= 512 } && s.All(c => c >= ' ' && c != '\u007f');

    /// <summary>
    /// The scopes of a request. openid is required; profile is granted; a standard client is granted email, roles and offline_access too; everything else is passed over without an error (OIDC Core 3.1.2.1 allows that),
    /// so a base app that asks for offline_access gets no refresh token, as before. Gives the granted scopes, or null when openid is missing.
    /// </summary>
    public static string[]? GrantedScopes(string? scope, bool standard = false)
    {
        if (scope is null || scope.Length > 512) return null;
        var asked = scope.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        if (!asked.Contains(Openid)) return null;
        var allowed = standard ? StandardScopes : BaseScopes;
        return asked.Where(allowed.Contains).Distinct().ToArray();
    }

    // ---- addresses ----

    public static bool RoleOk(string? role) => role is not null && RoleShape().IsMatch(role);

    /// <summary>
    /// An address JulOS sends something to (return, after sign-out, logout token): absolute, https (http only to localhost, 127.0.0.1, ::1 and *.localhost for development), no user and password, no fragment, at most 300 characters.
    /// A return address is compared exactly; there are no wildcards. Gives the problem as an English sentence, or null.
    /// </summary>
    public static string? UriProblem(string? value, bool allowQuery = true)
    {
        if (string.IsNullOrWhiteSpace(value) || value.Length > 300 || value.Any(c => char.IsControl(c) || char.IsWhiteSpace(c))) return "The address is missing or too long.";
        if (!Uri.TryCreate(value, UriKind.Absolute, out var uri) || uri.Host.Length == 0) return $"{Short(value)}: not a valid address.";
        if (uri.Scheme is not ("https" or "http")) return $"{Short(value)}: https only (or http to localhost).";
        if (uri.Scheme == "http" && !IsLoopbackName(uri.Host)) return $"{Short(value)}: http only to localhost, otherwise https.";
        if (uri.UserInfo.Length > 0) return $"{Short(value)}: no user and password.";
        if (uri.Fragment.Length > 0 || value.Contains('#')) return $"{Short(value)}: no fragment (#).";
        if (!allowQuery && uri.Query.Length > 0) return $"{Short(value)}: no query (?).";
        if (value.Contains('*')) return $"{Short(value)}: no wildcards, the address counts exactly as written.";
        return null;
    }

    /// <summary>
    /// The address for the logout token: like any address, but http only when the issuer itself is http-localhost (development); an IP address that is never allowed (loopback, link-local, metadata), or one of the local network without the app's tick, is refused
    /// when it is entered. When connecting, <see cref="IssuerNet"/> checks once more.
    /// </summary>
    public static string? BackchannelProblem(string? value, string? issuer, bool allowPrivate)
    {
        if (UriProblem(value) is { } p) return p;
        var policy = IssuerNetPolicy.For(allowPrivate, issuer);
        if (value!.StartsWith("http:", StringComparison.OrdinalIgnoreCase) && !policy.Dev) return $"{Short(value)}: https only.";
        return IssuerNet.LiteralProblem(value, policy) is { } lp ? $"{Short(value)}: {lp}" : null;
    }

    private static string Short(string s) => s.Length <= 60 ? s : s[..60] + "…";

    public static bool IsLoopbackName(string host) =>
        host.Equals("localhost", StringComparison.OrdinalIgnoreCase) || host.EndsWith(".localhost", StringComparison.OrdinalIgnoreCase)
        || (System.Net.IPAddress.TryParse(host.Trim('[', ']'), out var ip) && System.Net.IPAddress.IsLoopback(ip));

    /// <summary>The address of the instance (the issuer): https or, for development, http to localhost; no query, no fragment, no trailing slash.</summary>
    public static (string? Issuer, string? Error) CheckIssuer(string? value)
    {
        var v = (value ?? "").Trim().TrimEnd('/');
        if (v.Length == 0) return (null, "The public address is missing.");
        if (UriProblem(v, allowQuery: false) is { } p) return (null, p);
        return (v, null);
    }

    // ---- the way back ----

    /// <summary>
    /// Where the browser goes after a sign-out that an app asked for, or null (then the page "signed out" of the centre): only with a valid hint of an app that is ON, and only to an address that is entered for that app, compared exactly (else an open redirect). A blocked app
    /// gets nothing here, as it gets nothing at the other doors. The one place both the door (<c>/oidc/end-session</c>) and the question page use.
    /// </summary>
    public static string? PostLogoutTarget(SignOutHint? hint, string? wanted) =>
        hint is { App.Enabled: true } && wanted is not null && hint.App.PostLogoutUris.Contains(wanted, StringComparer.Ordinal) ? wanted : null;

    /// <summary>Appends fields to the address (the query of a registered address stays). Values are encoded; a null value is left out.</summary>
    public static string WithQuery(string uri, params (string Key, string? Value)[] fields)
    {
        var sb = new StringBuilder(uri);
        sb.Append(uri.Contains('?') ? '&' : '?');
        var first = true;
        foreach (var (k, v) in fields)
        {
            if (v is null) continue;
            if (!first) sb.Append('&');
            first = false;
            sb.Append(Uri.EscapeDataString(k)).Append('=').Append(Uri.EscapeDataString(v));
        }
        return sb.ToString();
    }
}

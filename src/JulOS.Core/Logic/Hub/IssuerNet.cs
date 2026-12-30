using System.Net;
using Base.Web.Net;

namespace JulOS.Hub;

/// <summary>Where JulOS may send a logout token. Dev: the issuer itself is http-localhost (development); then loopback and the local network are allowed too.</summary>
public readonly record struct IssuerNetPolicy(bool AllowPrivate, bool Dev)
{
    public static IssuerNetPolicy For(bool appAllowsPrivate, string? issuer) => new(appAllowsPrivate, IssuerNet.IsDevIssuer(issuer));
}

/// <summary>
/// Which target addresses a call to an app may reach (protection against SSRF): base's one guard, <see cref="Outbound"/> (SEC-09), with the allowances of the family's apps. The address of an app is entered by an administrator and checked again on every connect, after
/// the name was resolved. Never link-local (the cloud metadata), "unspecified" or multicast; an address of the local network only with the app's tick (the apps of a family live there); loopback (JulOS itself and everything that listens only locally) only in
/// development (<see cref="IssuerNetPolicy.Dev"/>), where the local network is open too. An IPv4 address inside a NAT64 one is judged as that address; the tunnels 6to4 and Teredo never.
/// </summary>
public static class IssuerNet
{
    public static bool IsDevIssuer(string? issuer) =>
        issuer is not null && Uri.TryCreate(issuer, UriKind.Absolute, out var u) && u.Scheme == "http" && IssuerRules.IsLoopbackName(u.Host);

    // on top of what Outbound never allows: 192.0.0.0/24 (the metadata of some providers), 6to4 and Teredo (another address hides inside)
    private static readonly System.Net.IPNetwork[] Never = [System.Net.IPNetwork.Parse("192.0.0.0/24"), System.Net.IPNetwork.Parse("2002::/16"), System.Net.IPNetwork.Parse("2001::/32")];
    private static readonly System.Net.IPNetwork[] NeverButInDevelopment = [.. Never, System.Net.IPNetwork.Parse("127.0.0.0/8"), System.Net.IPNetwork.Parse("::1/128")];

    /// <summary>The rules of <see cref="Outbound"/> for a policy: numbers and the names of a local network are fine (a container's name), and of several addresses of a name the allowed ones are taken.</summary>
    public static OutboundRules Rules(IssuerNetPolicy policy) => new(AllowPrivate: policy.AllowPrivate || policy.Dev, AllowLiterals: true, AllowLocalNames: true, SkipRefused: true,
        Refused: policy.Dev ? Never : NeverButInDevelopment);

    public static bool Allowed(IPAddress address, IssuerNetPolicy policy) => Outbound.IsAllowed(address, Rules(policy));

    /// <summary>A problem when the address (an IP value in it) is not allowed already when it is entered. Names can only be checked when connecting.</summary>
    public static string? LiteralProblem(string uri, IssuerNetPolicy policy)
    {
        if (!Uri.TryCreate(uri, UriKind.Absolute, out var u)) return null;
        var host = u.Host.Trim('[', ']');
        if (IPAddress.TryParse(host, out var ip))
        {
            if (Allowed(ip, policy)) return null;
            return IPAddress.IsLoopback(ip) ? "Loopback is not allowed." : Allowed(ip, new IssuerNetPolicy(true, false)) ? "An address of the local network: tick \"app on the local network\"." : "This address is not allowed (link-local, metadata, reserved).";
        }
        // a name that means loopback can be seen without resolving it
        if (IssuerRules.IsLoopbackName(u.Host) && !policy.Dev) return "localhost is not allowed.";
        return null;
    }
}

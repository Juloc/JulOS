using System.Net;
using System.Net.Sockets;

namespace JulOS.Hub;

/// <summary>Where JulOS may send a logout token. Dev: the issuer itself is http-localhost (development); then loopback and the local network are allowed too.</summary>
public readonly record struct IssuerNetPolicy(bool AllowPrivate, bool Dev)
{
    public static IssuerNetPolicy For(bool appAllowsPrivate, string? issuer) => new(appAllowsPrivate, IssuerNet.IsDevIssuer(issuer));
}

/// <summary>
/// Which target addresses the delivery of logout tokens may reach (protection against SSRF). The address of an app is entered by an administrator, but it is checked on every connect, after the name was resolved (a name that
/// only later points to an inner address does not help): never loopback (JulOS itself and everything that listens only locally), never link-local (169.254.0.0/16 with the cloud metadata, fe80::/10), never "unspecified",
/// multicast or broadcast; the IPv6 ranges that carry an IPv4 address (NAT64, 6to4, Teredo) never, so no inner IPv4 address hides in them; addresses of the local network only with the app's tick. Only in development (<see cref="IssuerNetPolicy.Dev"/>) loopback is allowed too.
/// </summary>
public static class IssuerNet
{
    public static bool IsDevIssuer(string? issuer) =>
        issuer is not null && Uri.TryCreate(issuer, UriKind.Absolute, out var u) && u.Scheme == "http" && IssuerRules.IsLoopbackName(u.Host);

    public static bool Allowed(IPAddress address, IssuerNetPolicy policy)
    {
        if (address.IsIPv4MappedToIPv6) address = address.MapToIPv4();
        if (address.Equals(IPAddress.Any) || address.Equals(IPAddress.IPv6Any) || address.Equals(IPAddress.Broadcast)) return false;
        if (address.AddressFamily == AddressFamily.InterNetworkV6 && (address.IsIPv6Multicast || address.IsIPv6LinkLocal || address.IsIPv6SiteLocal)) return false;
        if (IPAddress.IsLoopback(address)) return policy.Dev;
        if (address.AddressFamily == AddressFamily.InterNetwork)
        {
            var b = address.GetAddressBytes();
            if (b[0] == 0 || b[0] >= 224) return false;                                    // 0.0.0.0/8, multicast and reserved
            if (b[0] == 169 && b[1] == 254) return false;                                  // link-local, among them 169.254.169.254 (metadata)
            if (b[0] == 192 && b[1] == 0 && b[2] == 0) return false;                       // 192.0.0.0/24 (among others the metadata of some providers)
            if (IsPrivate4(b)) return policy.AllowPrivate || policy.Dev;
        }
        else if (address.AddressFamily == AddressFamily.InterNetworkV6)
        {
            var b = address.GetAddressBytes();
            // the ranges that carry an IPv4 address inside (a way around the IPv4 rules above, so none of them is reachable at all): NAT64 (64:ff9b::/96 and 64:ff9b:1::/48), 6to4 (2002::/16) and Teredo (2001::/32)
            if (b[0] == 0x00 && b[1] == 0x64 && b[2] == 0xff && b[3] == 0x9b && ((b[4] == 0 && b[5] == 0 && b[6] == 0 && b[7] == 0 && b[8] == 0 && b[9] == 0 && b[10] == 0 && b[11] == 0) || (b[4] == 0x00 && b[5] == 0x01))) return false;
            if (b[0] == 0x20 && (b[1] == 0x02 || (b[1] == 0x01 && b[2] == 0 && b[3] == 0))) return false;
            if (b[0] == 0xfd && b[1] == 0x00 && b[2] == 0x0e && b[3] == 0xc2) return false;   // fd00:ec2::/32 (metadata at AWS)
            if ((b[0] & 0xfe) == 0xfc) return policy.AllowPrivate || policy.Dev;           // fc00::/7 (local network)
        }
        return true;
    }

    private static bool IsPrivate4(byte[] b) =>
        b[0] == 10 || (b[0] == 172 && b[1] is >= 16 and <= 31) || (b[0] == 192 && b[1] == 168) || (b[0] == 100 && b[1] is >= 64 and <= 127);   // last: 100.64.0.0/10 (CGNAT, VPN networks for example)

    /// <summary>A problem when the address (an IP value in it) is not allowed already when it is entered. Names can only be checked when connecting.</summary>
    public static string? LiteralProblem(string uri, IssuerNetPolicy policy)
    {
        if (!Uri.TryCreate(uri, UriKind.Absolute, out var u)) return null;
        var host = u.Host.Trim('[', ']');
        if (IPAddress.TryParse(host, out var ip))
        {
            if (Allowed(ip, policy)) return null;
            return IPAddress.IsLoopback(ip) ? "Loopback is not allowed." : IsLocalNetwork(ip) ? "An address of the local network: tick \"app on the local network\"." : "This address is not allowed (link-local, metadata, reserved).";
        }
        // a name that means loopback can be seen without resolving it
        if (IssuerRules.IsLoopbackName(u.Host) && !policy.Dev) return "localhost is not allowed.";
        return null;
    }

    public static bool IsLocalNetwork(IPAddress ip)
    {
        if (ip.IsIPv4MappedToIPv6) ip = ip.MapToIPv4();
        var b = ip.GetAddressBytes();
        return ip.AddressFamily == AddressFamily.InterNetwork ? IsPrivate4(b) : (b[0] & 0xfe) == 0xfc;
    }
}

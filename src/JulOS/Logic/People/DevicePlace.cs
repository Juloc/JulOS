using System.Net;
using System.Net.Sockets;

namespace JulOS.People;

/// <summary>Where a device was last seen, in one word, from its address alone (no place database): inside the home network or outside it. Pure.</summary>
public static class DevicePlace
{
    /// <summary>The text key of the place, or null when the address says nothing.</summary>
    public static string? Key(string? address)
    {
        if (!IPAddress.TryParse(address, out var ip)) return null;
        if (ip.IsIPv4MappedToIPv6) ip = ip.MapToIPv4();
        return IsHome(ip) ? "persons.place.home" : "persons.place.away";
    }

    private static bool IsHome(IPAddress ip)
    {
        if (IPAddress.IsLoopback(ip)) return true;
        var b = ip.GetAddressBytes();
        if (ip.AddressFamily == AddressFamily.InterNetwork)
            return b[0] == 10 || b[0] == 192 && b[1] == 168 || b[0] == 172 && b[1] is >= 16 and <= 31 || b[0] == 169 && b[1] == 254;
        return ip.IsIPv6LinkLocal || (b[0] & 0xfe) == 0xfc;
    }
}

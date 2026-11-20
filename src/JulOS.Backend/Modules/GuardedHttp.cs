using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;

namespace JulOS.Backend.Modules;

/// <summary>
/// Der gemeinsame, abgesicherte ausgehende HTTP-Weg fuer Dienste-Abfragen und alle Integrationen: keine Weiterleitungen (ein Token koennte sonst woandershin gehen),
/// kein Proxy aus der Umgebung, kurze Verbindungsfrist, und beim Verbinden wird die aufgeloeste Adresse gegen die Erlaubnisliste geprueft
/// (<see cref="ServiceHosts.AllowsAddress"/>), nicht nur der Name: ein Name, der auf eine oeffentliche Adresse zeigt, wird nie angesprochen (auch kein DNS-Rebinding).
/// Optional ein Zertifikat-Pin (SHA-256 des Serverzertifikats): ist er gesetzt, zaehlt allein er (die Kette wird nicht geprueft, selbstsignierte Ziele gehen),
/// und ein anderes Zertifikat bricht den Handshake ab, bevor irgendeine Anfrage oder ein Zugangsdatum gesendet wird.
/// </summary>
public static class GuardedHttp
{
    public static SocketsHttpHandler Handler(ServiceHosts hosts, string? pin = null, TimeSpan? connectTimeout = null)
    {
        var handler = new SocketsHttpHandler
        {
            AllowAutoRedirect = false, UseProxy = false, ConnectTimeout = connectTimeout ?? TimeSpan.FromSeconds(3),
            ConnectCallback = async (context, ct) =>
            {
                var host = context.DnsEndPoint.Host;
                var all = IPAddress.TryParse(host, out var literal) ? [literal] : await Dns.GetHostAddressesAsync(host, ct);
                var allowed = all.Where(a => hosts.AllowsAddress(host, a)).ToArray();
                if (allowed.Length == 0) throw new NotAllowedException();
                var socket = new Socket(SocketType.Stream, ProtocolType.Tcp) { NoDelay = true };
                try { await socket.ConnectAsync(allowed, context.DnsEndPoint.Port, ct); return new NetworkStream(socket, ownsSocket: true); }
                catch { socket.Dispose(); throw; }
            },
        };
        if (NormalizePin(pin) is { } wanted)
            handler.SslOptions.RemoteCertificateValidationCallback = (_, cert, _, _) => cert is not null && FixedTimeEquals(Fingerprint(cert), wanted);
        return handler;
    }

    /// <summary>SHA-256 des Zertifikats (der Blattzertifikats-Bytes) als 64 Kleinbuchstaben-Hex-Zeichen.</summary>
    public static string Fingerprint(X509Certificate cert) => Convert.ToHexStringLower(SHA256.HashData(cert.GetRawCertData()));

    /// <summary>Aus "AB:CD:..." oder "abcd..." die 64 Hex-Zeichen in Kleinbuchstaben; alles andere (auch leer) ergibt null.</summary>
    public static string? NormalizePin(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return null;
        var hex = text.Replace(":", "").Replace(" ", "").Trim().ToLowerInvariant();
        return hex.Length == 64 && hex.All(Uri.IsHexDigit) ? hex : null;
    }

    private static bool FixedTimeEquals(string a, string b) =>
        a.Length == b.Length && CryptographicOperations.FixedTimeEquals(System.Text.Encoding.ASCII.GetBytes(a), System.Text.Encoding.ASCII.GetBytes(b));

    /// <summary>
    /// Liest hoechstens <paramref name="max"/> Bytes. Ist die Antwort groesser, ist das ein Fehler (<see cref="InvalidDataException"/>), wenn <paramref name="cut"/> false ist;
    /// sonst wird der Rest verworfen und <c>Truncated</c> gesetzt (fuer Protokolle, bei denen ein Anfang genuegt).
    /// </summary>
    public static async Task<(byte[] Body, bool Truncated)> ReadAsync(HttpResponseMessage response, int max, bool cut, CancellationToken ct)
    {
        if (!cut) return (await OutboundHttp.ReadLimitedAsync(response, max, ct), false);
        await using var stream = await response.Content.ReadAsStreamAsync(ct);
        using var ms = new MemoryStream();
        var buffer = new byte[8192];
        int n;
        while ((n = await stream.ReadAsync(buffer, ct)) > 0)
        {
            var room = max - (int)ms.Length;
            if (n > room) { ms.Write(buffer, 0, room); return (ms.ToArray(), true); }
            ms.Write(buffer, 0, n);
        }
        return (ms.ToArray(), false);
    }
}

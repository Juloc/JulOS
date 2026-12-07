using System.Net;
using System.Net.Http.Headers;
using System.Net.Sockets;

namespace JulOS.Hub;

/// <summary>
/// How JulOS calls the address of an app (the back-channel logout). The one client of the sign-in centre for another server (CODE-02: <c>Integrations/</c> is where a system outside is spoken to): no redirects, no proxy of the environment, short times, and the
/// target is checked AFTER the name is resolved, at the moment of connecting (<see cref="IssuerNet"/>: a name that points to loopback, link-local or, without the app's tick, the local network is never contacted; a check of the text alone could be fooled by DNS).
/// A test sets <see cref="Create"/> to reach its own stand-in.
/// </summary>
public sealed class IssuerHttp
{
    public Func<IssuerNetPolicy, HttpClient> Create { get; set; } = Guarded;

    public static HttpClient Guarded(IssuerNetPolicy policy) => new(new SocketsHttpHandler
    {
        AllowAutoRedirect = false, UseProxy = false, ConnectTimeout = TimeSpan.FromSeconds(3),
        ConnectCallback = async (context, ct) =>
        {
            var host = context.DnsEndPoint.Host;
            var all = IPAddress.TryParse(host.Trim('[', ']'), out var literal) ? [literal] : await Dns.GetHostAddressesAsync(host, ct);
            var allowed = all.Where(a => IssuerNet.Allowed(a, policy)).ToArray();
            if (allowed.Length == 0) throw new HttpRequestException("The target is not allowed.");
            var socket = new Socket(SocketType.Stream, ProtocolType.Tcp) { NoDelay = true };
            try { await socket.ConnectAsync(allowed, context.DnsEndPoint.Port, ct); return new NetworkStream(socket, ownsSocket: true); }
            catch { socket.Dispose(); throw; }
        },
    }, disposeHandler: true)
    {
        Timeout = TimeSpan.FromSeconds(5),
        DefaultRequestHeaders = { UserAgent = { new ProductInfoHeaderValue("JulOS", null) } },
    };
}

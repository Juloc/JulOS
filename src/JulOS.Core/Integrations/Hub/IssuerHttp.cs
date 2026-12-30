using System.Net.Http.Headers;
using Base.Web.Net;

namespace JulOS.Hub;

/// <summary>
/// How JulOS calls the address of an app (the back-channel logout). The one client of the sign-in centre for another server (CODE-02: <c>Integrations/</c> is where a system outside is spoken to): no redirects, no proxy of the environment, short times, and the
/// target is checked AFTER the name is resolved, at the moment of connecting (base's <see cref="Outbound"/> with the rules of <see cref="IssuerNet"/>: a name that points to loopback, link-local or, without the app's tick, the local network is never contacted; a check of the text alone could be fooled by DNS).
/// A test sets <see cref="Create"/> to reach its own stand-in.
/// </summary>
public sealed class IssuerHttp
{
    public Func<IssuerNetPolicy, HttpClient> Create { get; set; } = Guarded;

    public static HttpClient Guarded(IssuerNetPolicy policy)
    {
        var handler = Outbound.CreateHandler(IssuerNet.Rules(policy));          // no redirect, no proxy, no cookie; judged on what the name resolves to
        handler.ConnectTimeout = TimeSpan.FromSeconds(3);
        return new HttpClient(handler, disposeHandler: true)
        {
            Timeout = TimeSpan.FromSeconds(5),
            DefaultRequestHeaders = { UserAgent = { new ProductInfoHeaderValue("JulOS", null) } },
        };
    }
}

using System.Net;
using System.Net.Security;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using JulOS.Backend.Integrations;
using JulOS.Backend.Modules;

namespace JulOS.Backend.Tests;

/// <summary>Der gemeinsame HTTP-Weg: Zertifikat-Pin mit einem echten TLS-Handshake auf Loopback (Wegwerf-Zertifikate), Erlaubnisliste beim Verbinden, keine Weiterleitungen, Groessengrenze.</summary>
public sealed class GuardedHttpTests
{
    private static X509Certificate2 SelfSigned(string name)
    {
        using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var req = new CertificateRequest($"CN={name}", key, HashAlgorithmName.SHA256);
        using var cert = req.CreateSelfSigned(DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddDays(30));
        return X509CertificateLoader.LoadPkcs12(cert.Export(X509ContentType.Pfx), null);
    }

    /// <summary>Ein winziger HTTP-Server auf Loopback (mit oder ohne TLS), der die ankommenden Anfragen zaehlt.</summary>
    private sealed class Server : IAsyncDisposable
    {
        private readonly TcpListener _listener = new(IPAddress.Loopback, 0);
        private readonly CancellationTokenSource _stop = new();
        private readonly Task _loop;
        public int Requests;
        public int Port => ((IPEndPoint)_listener.LocalEndpoint).Port;

        public Server(X509Certificate2? cert, string response)
        {
            _listener.Start();
            _loop = Task.Run(async () =>
            {
                while (!_stop.IsCancellationRequested)
                {
                    TcpClient client;
                    try { client = await _listener.AcceptTcpClientAsync(_stop.Token); } catch (OperationCanceledException) { return; }
                    _ = Task.Run(async () =>
                    {
                        using (client)
                        {
                            try
                            {
                                Stream stream = client.GetStream();
                                if (cert is not null)
                                {
                                    var ssl = new SslStream(stream);
                                    await ssl.AuthenticateAsServerAsync(new SslServerAuthenticationOptions { ServerCertificate = cert });
                                    stream = ssl;
                                }
                                var buf = new byte[4096];
                                var n = await stream.ReadAsync(buf);
                                if (n > 0) Interlocked.Increment(ref Requests);
                                await stream.WriteAsync(Encoding.ASCII.GetBytes(response));
                                await stream.FlushAsync();
                                await Task.Delay(100);
                            }
                            catch (Exception e) when (e is IOException or System.Security.Authentication.AuthenticationException or ObjectDisposedException) { /* der Client hat abgebrochen: gewollt */ }
                        }
                    });
                }
            });
        }

        public async ValueTask DisposeAsync() { _stop.Cancel(); _listener.Stop(); await _loop; }
    }

    private const string Ok = "HTTP/1.1 200 OK\r\nContent-Length: 2\r\nConnection: close\r\n\r\nok";

    private static IntegrationContext Ctx(int port, string scheme, string pin = "", int maxKb = 256) =>
        new(new IntegrationRecord(Guid.NewGuid(), "fake", "F", "box", 0, "", ModuleMode.Read, false, "", pin, "{}", 30, 5, maxKb, false, false), new Uri($"{scheme}://127.0.0.1:{port}"), ModuleMode.Read,
            new HttpClient(GuardedHttp.Handler(new ServiceHosts(null, null), pin), true) { Timeout = Timeout.InfiniteTimeSpan }, new ServiceHosts(null, null), TimeProvider.System, new CountingSecrets(null!), new SemaphoreSlim(4));

    [Fact]
    public async Task A_matching_pin_passes_even_for_a_self_signed_certificate()
    {
        using var cert = SelfSigned("wegwerf-ziel");
        await using var server = new Server(cert, Ok);
        var res = await Ctx(server.Port, "https", GuardedHttp.Fingerprint(cert)).GetAsync("/x", CancellationToken.None);
        Assert.Equal((200, "ok"), (res.Status, Encoding.ASCII.GetString(res.Body)));
        Assert.Equal(1, server.Requests);
    }

    [Fact]
    public async Task A_different_certificate_is_refused_before_any_request_is_sent()
    {
        using var served = SelfSigned("wegwerf-ziel");
        using var other = SelfSigned("anderes-zertifikat");
        await using var server = new Server(served, Ok);
        var e = await Assert.ThrowsAsync<IntegrationException>(() => Ctx(server.Port, "https", GuardedHttp.Fingerprint(other)).GetAsync("/x", CancellationToken.None));
        Assert.Equal("tlsChanged", e.Code);
        await Task.Delay(200);
        Assert.Equal(0, server.Requests);                         // nicht einmal die Anfrage (und damit kein Zugang) ging hinaus
    }

    [Fact]
    public async Task Without_a_pin_a_self_signed_certificate_is_not_trusted_and_nothing_is_sent()
    {
        using var cert = SelfSigned("wegwerf-ziel");
        await using var server = new Server(cert, Ok);
        var e = await Assert.ThrowsAsync<IntegrationException>(() => Ctx(server.Port, "https").GetAsync("/x", CancellationToken.None));
        Assert.Equal("tls", e.Code);
        await Task.Delay(200);
        Assert.Equal(0, server.Requests);
    }

    [Theory]
    [InlineData("AB:CD", null)]
    [InlineData("", null)]
    [InlineData("zz", null)]
    public void Pins_that_are_not_sha256_hex_are_not_pins(string text, string? expected) => Assert.Equal(expected, GuardedHttp.NormalizePin(text));

    [Fact]
    public void Pins_are_normalised_to_lower_case_hex_without_separators()
    {
        var hex = string.Concat(Enumerable.Range(0, 32).Select(i => i.ToString("X2")));
        var colon = string.Join(':', Enumerable.Range(0, 32).Select(i => i.ToString("X2")));
        Assert.Equal(hex.ToLowerInvariant(), GuardedHttp.NormalizePin(colon));
        Assert.Equal(hex.ToLowerInvariant(), GuardedHttp.NormalizePin(" " + hex + " "));
    }

    [Fact]
    public async Task A_name_or_address_that_is_not_allowed_is_refused_at_connect_time_without_a_connection()
    {
        // 203.0.113.5 (Dokumentationsnetz) ist keine private Adresse: ohne Liste nie angesprochen; Link-Local (Metadaten-Dienst) auch mit Liste nicht
        using var http = new HttpClient(GuardedHttp.Handler(new ServiceHosts(null, null)));
        var e = await Assert.ThrowsAsync<HttpRequestException>(() => http.GetAsync("http://203.0.113.5:9/"));
        Assert.IsType<NotAllowedException>(e.InnerException);
        using var listed = new HttpClient(GuardedHttp.Handler(new ServiceHosts("169.254.169.254", null)));
        Assert.IsType<NotAllowedException>((await Assert.ThrowsAsync<HttpRequestException>(() => listed.GetAsync("http://169.254.169.254/"))).InnerException);
    }

    [Fact]
    public async Task The_context_maps_not_allowed_and_never_follows_a_redirect()
    {
        var ctx = new IntegrationContext(new IntegrationRecord(Guid.NewGuid(), "fake", "F", "box", 0, "", ModuleMode.Read, false, "", "", "{}", 30, 5, 256, false, false), new Uri("http://203.0.113.5:9"), ModuleMode.Read,
            new HttpClient(GuardedHttp.Handler(new ServiceHosts(null, null))), new ServiceHosts(null, null), TimeProvider.System, new CountingSecrets(null!), new SemaphoreSlim(4));
        Assert.Equal("notAllowed", (await Assert.ThrowsAsync<IntegrationException>(() => ctx.GetAsync("/x", CancellationToken.None))).Code);

        await using var redirecting = new Server(null, "HTTP/1.1 302 Found\r\nLocation: http://169.254.169.254/latest\r\nContent-Length: 0\r\nConnection: close\r\n\r\n");
        var e = await Assert.ThrowsAsync<IntegrationException>(() => Ctx(redirecting.Port, "http").GetAsync("/x", CancellationToken.None));
        Assert.Equal(("status", 302), (e.Code, e.HttpStatus));
        Assert.Equal(1, redirecting.Requests);
    }

    [Fact]
    public async Task A_body_over_the_limit_is_too_large_and_can_be_cut_where_the_caller_allows_it()
    {
        var big = new string('x', 100_000);
        await using var server = new Server(null, $"HTTP/1.1 200 OK\r\nContent-Length: {big.Length}\r\nConnection: close\r\n\r\n{big}");
        var e = await Assert.ThrowsAsync<IntegrationException>(() => Ctx(server.Port, "http", maxKb: 64).GetAsync("/x", CancellationToken.None));
        Assert.Equal("tooLarge", e.Code);
        var cut = await Ctx(server.Port, "http", maxKb: 64).GetAsync("/x", CancellationToken.None, maxBytes: 1000, cut: true);
        Assert.Equal((1000, true), (cut.Body.Length, cut.Truncated));
    }

    [Fact]
    public async Task A_path_that_could_leave_the_address_is_refused_before_anything_is_sent()
    {
        await using var server = new Server(null, Ok);
        var ctx = Ctx(server.Port, "http");
        foreach (var bad in new[] { "//evil.example/x", "x", "", "/a\\b", "/a\nb" })
            await Assert.ThrowsAsync<ArgumentException>(() => ctx.GetAsync(bad, CancellationToken.None));
        Assert.Equal(0, server.Requests);
    }

    [Fact]
    public async Task A_refused_connection_and_a_slow_answer_have_their_own_codes()
    {
        var closed = new TcpListener(IPAddress.Loopback, 0); closed.Start(); var port = ((IPEndPoint)closed.LocalEndpoint).Port; closed.Stop();
        Assert.Equal("refused", (await Assert.ThrowsAsync<IntegrationException>(() => Ctx(port, "http").GetAsync("/x", CancellationToken.None))).Code);
        using var silent = new TcpListener(IPAddress.Loopback, 0); silent.Start();
        var row = new IntegrationRecord(Guid.NewGuid(), "fake", "F", "box", 0, "", ModuleMode.Read, false, "", "", "{}", 30, 2, 256, false, false);
        var ctx = new IntegrationContext(row, new Uri($"http://127.0.0.1:{((IPEndPoint)silent.LocalEndpoint).Port}"), ModuleMode.Read, new HttpClient(GuardedHttp.Handler(new ServiceHosts(null, null))) { Timeout = Timeout.InfiniteTimeSpan },
            new ServiceHosts(null, null), TimeProvider.System, new CountingSecrets(null!), new SemaphoreSlim(4));
        Assert.Equal("timeout", (await Assert.ThrowsAsync<IntegrationException>(() => ctx.GetAsync("/x", CancellationToken.None))).Code);
    }
}

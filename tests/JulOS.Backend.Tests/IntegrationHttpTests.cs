using System.Net;
using JulOS.Backend.Integrations;
using JulOS.Backend.Modules;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using static JulOS.Backend.Tests.ApiKit;

namespace JulOS.Backend.Tests;

/// <summary>Die Wege unter /api/integrations mit echter Middleware und Datenbank: Sitzung, 404 bei aus, Obergrenze, Selbsttest, Not-Aus, keine Geheimnisse in Antworten oder im Log.</summary>
public sealed class IntegrationHttpTests
{
    private static readonly string Key = Convert.ToBase64String(Enumerable.Range(1, 32).Select(i => (byte)i).ToArray());
    private const string Secret = "wegwerf-http-geheimnis-815";

    private sealed class Server(TestDb db, Dictionary<string, string> settings, FakeDockerProxy? docker = null, FakeIntegration? fake = null, List<string>? log = null) : WebApplicationFactory<Program>
    {
        public HttpClient Http() => CreateClient(new WebApplicationFactoryClientOptions { HandleCookies = false });

        protected override void ConfigureWebHost(IWebHostBuilder builder)
        {
            builder.UseSetting("JULOS_DB", db.ConnectionString);
            builder.UseSetting("JULOS_SETUP_CODE", SetupCode);
            builder.UseSetting("JULOS_SECRET_KEY", Key);
            foreach (var (k, v) in settings) builder.UseSetting(k, v);
            builder.ConfigureServices(s => s.AddTransient<IStartupFilter, LoopbackFilter>());
            builder.ConfigureTestServices(s =>
            {
                if (docker is not null) s.AddSingleton(new IntegrationHttpFactory(new ServiceHosts(null, null), _ => docker));
                if (fake is not null) s.AddSingleton<IIntegration>(fake);
                if (log is not null) s.AddLogging(b => b.SetMinimumLevel(LogLevel.Trace).AddProvider(new Capture(log)));
            });
        }
    }

    private static Dictionary<string, string> DockerRead() => new() { ["JULOS_DOCKER"] = "read", ["JULOS_DOCKER_URL"] = "http://docker-proxy:2375" };

    private static async Task<string> DockerId(HttpClient c, string cookie) =>
        (await Json(await c.SendAsync(Req(HttpMethod.Get, "/api/integrations", cookie)))).GetProperty("integrations")[0].GetProperty("id").GetString()!;

    [Fact]
    public async Task Without_a_session_every_integration_path_is_refused()
    {
        await using var db = await TestDb.CreateAsync();
        await using var app = new Server(db, DockerRead(), new FakeDockerProxy());
        var c = app.Http();
        var id = Guid.NewGuid();
        var paths = new (HttpMethod, string)[]
        {
            (HttpMethod.Get, "/api/integrations"), (HttpMethod.Get, "/api/integrations/audit"), (HttpMethod.Get, "/api/integrations/updates"),
            (HttpMethod.Get, $"/api/integrations/{id}/config"), (HttpMethod.Put, $"/api/integrations/{id}/config"), (HttpMethod.Get, $"/api/integrations/{id}/status"), (HttpMethod.Post, $"/api/integrations/{id}/check"),
            (HttpMethod.Get, $"/api/integrations/{id}/items"), (HttpMethod.Get, $"/api/integrations/{id}/stats?ids=a"), (HttpMethod.Get, $"/api/integrations/{id}/logs?item=a"), (HttpMethod.Get, $"/api/integrations/{id}/updates"),
            (HttpMethod.Post, $"/api/integrations/{id}/test"), (HttpMethod.Post, $"/api/integrations/{id}/pause"), (HttpMethod.Post, $"/api/integrations/{id}/resume"), (HttpMethod.Get, $"/api/integrations/{id}/audit"),
        };
        foreach (var (m, url) in paths)
            Assert.Equal(HttpStatusCode.Unauthorized, (await c.SendAsync(Req(m, url, null, m == HttpMethod.Get ? null : new { level = "read" }))).StatusCode);
    }

    [Fact]
    public async Task By_default_everything_is_off_every_path_answers_404_and_modules_says_so()
    {
        await using var db = await TestDb.CreateAsync();
        await using var app = new Server(db, [], new FakeDockerProxy());
        var c = app.Http();
        var (cookie, _) = await SignedInAsync(c, db);
        Assert.Empty((await Json(await c.SendAsync(Req(HttpMethod.Get, "/api/modules", cookie)))).GetProperty("integrations").EnumerateObject());
        var id = Guid.NewGuid();
        foreach (var (m, url) in new (HttpMethod, string)[]
        {
            (HttpMethod.Get, "/api/integrations"), (HttpMethod.Get, $"/api/integrations/{id}/config"), (HttpMethod.Put, $"/api/integrations/{id}/config"), (HttpMethod.Get, $"/api/integrations/{id}/status"),
            (HttpMethod.Post, $"/api/integrations/{id}/check"), (HttpMethod.Get, $"/api/integrations/{id}/items"), (HttpMethod.Post, $"/api/integrations/{id}/test"), (HttpMethod.Post, $"/api/integrations/{id}/pause"),
            (HttpMethod.Get, $"/api/integrations/{id}/audit"), (HttpMethod.Get, $"/api/integrations/{id}/logs?item=a"), (HttpMethod.Get, $"/api/integrations/{id}/stats?ids=a"),
        })
            Assert.Equal(HttpStatusCode.NotFound, (await c.SendAsync(Req(m, url, cookie, m == HttpMethod.Get ? null : new { level = "read" }))).StatusCode);
        Assert.Equal(0L, await db.ScalarAsync<long>("select count(*) from integrations"));      // aus: nicht einmal eine Zeile entsteht
    }

    [Fact]
    public async Task Docker_from_setup_to_status_items_stats_logs_test_and_emergency_stop()
    {
        var proxy = new FakeDockerProxy();
        await using var db = await TestDb.CreateAsync();
        await using var app = new Server(db, DockerRead(), proxy);
        var c = app.Http();
        var (cookie, _) = await SignedInAsync(c, db);

        Assert.Equal("read", (await Json(await c.SendAsync(Req(HttpMethod.Get, "/api/modules", cookie)))).GetProperty("integrations").GetProperty("docker").GetString());
        var list = await Json(await c.SendAsync(Req(HttpMethod.Get, "/api/integrations", cookie)));
        var docker = list.GetProperty("integrations")[0];
        var id = docker.GetProperty("id").GetString()!;
        Assert.Equal(("docker", "off", "read", "env", false), (docker.GetProperty("kind").GetString(), docker.GetProperty("level").GetString(), docker.GetProperty("ceiling").GetString(), docker.GetProperty("source").GetString(), docker.GetProperty("virtual").GetBoolean()));
        Assert.Equal("off", (await Json(await c.SendAsync(Req(HttpMethod.Get, $"/api/integrations/{id}/status", cookie)))).GetProperty("state").GetString());
        Assert.Empty(proxy.Requests);                                                               // aus: nichts wird abgefragt

        // einschalten: Selbsttest, dann read
        var on = await c.SendAsync(Req(HttpMethod.Put, $"/api/integrations/{id}/config", cookie, new { level = "read" }));
        Assert.Equal(HttpStatusCode.OK, on.StatusCode);
        Assert.Equal("read", (await Json(on)).GetProperty("effectiveLevel").GetString());

        var status = await Json(await c.SendAsync(Req(HttpMethod.Get, $"/api/integrations/{id}/status", cookie)));
        Assert.Equal(("up", "bad", 6), (status.GetProperty("state").GetString(), status.GetProperty("light").GetString(), status.GetProperty("itemCount").GetInt32()));
        Assert.Equal(3, status.GetProperty("metrics").EnumerateArray().First(m => m.GetProperty("key").GetString() == "running").GetProperty("number").GetInt32());

        var items = (await Json(await c.SendAsync(Req(HttpMethod.Get, $"/api/integrations/{id}/items?type=container", cookie)))).GetProperty("items");
        Assert.Equal(6, items.GetArrayLength());
        Assert.Equal("shop", items.EnumerateArray().First(i => i.GetProperty("name").GetString() == "shop-web-1").GetProperty("group").GetString());

        var stats = await Json(await c.SendAsync(Req(HttpMethod.Get, $"/api/integrations/{id}/stats?ids={FakeDockerProxy.Web}", cookie)));
        Assert.Equal(40.0, stats.GetProperty("stats")[0].GetProperty("cpuPercent").GetDouble());
        Assert.Equal(HttpStatusCode.NotFound, (await c.SendAsync(Req(HttpMethod.Get, $"/api/integrations/{id}/stats?ids=nicht-da", cookie))).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await c.SendAsync(Req(HttpMethod.Get, $"/api/integrations/{id}/logs?item={FakeDockerProxy.Web}", cookie))).StatusCode);
        var logs = await Json(await c.SendAsync(Req(HttpMethod.Get, $"/api/integrations/{id}/logs?item={FakeDockerProxy.Proxy}&tail=20", cookie)));
        Assert.Equal(2, logs.GetProperty("lines").GetArrayLength());

        var test = await Json(await c.SendAsync(Req(HttpMethod.Post, $"/api/integrations/{id}/test", cookie, new { })));
        Assert.True(test.GetProperty("ok").GetBoolean());
        Assert.Equal("27.3.1", test.GetProperty("info").GetProperty("version").GetString());

        // Not-Aus
        var requests = proxy.Requests.Count;
        Assert.True((await Json(await c.SendAsync(Req(HttpMethod.Post, $"/api/integrations/{id}/pause", cookie, new { })))).GetProperty("paused").GetBoolean());
        Assert.Equal("paused", (await Json(await c.SendAsync(Req(HttpMethod.Get, $"/api/integrations/{id}/status", cookie)))).GetProperty("state").GetString());
        Assert.Equal(HttpStatusCode.Conflict, (await c.SendAsync(Req(HttpMethod.Get, $"/api/integrations/{id}/logs?item={FakeDockerProxy.Proxy}", cookie))).StatusCode);
        Assert.Equal(requests, proxy.Requests.Count);

        var history = (await Json(await c.SendAsync(Req(HttpMethod.Get, $"/api/integrations/{id}/audit", cookie)))).GetProperty("entries");
        Assert.Equal(new[] { "pause", "test", "level" }, history.EnumerateArray().Select(e => e.GetProperty("action").GetString()).Take(3));
        Assert.Equal("jul", history[0].GetProperty("userName").GetString());
        var all = (await Json(await c.SendAsync(Req(HttpMethod.Get, "/api/integrations/audit", cookie)))).GetProperty("entries");
        Assert.True(all.GetArrayLength() >= 3);
    }

    [Fact]
    public async Task The_ui_cannot_raise_the_level_above_the_server_ceiling_and_the_attempt_is_in_the_history()
    {
        await using var db = await TestDb.CreateAsync();
        await using var app = new Server(db, DockerRead(), new FakeDockerProxy());
        var c = app.Http();
        var (cookie, _) = await SignedInAsync(c, db);
        var id = await DockerId(c, cookie);
        var r = await c.SendAsync(Req(HttpMethod.Put, $"/api/integrations/{id}/config", cookie, new { level = "control" }));
        Assert.Equal(HttpStatusCode.Forbidden, r.StatusCode);
        Assert.Contains("Obergrenze", (await Json(r)).GetProperty("error").GetString());
        var e = (await Json(await c.SendAsync(Req(HttpMethod.Get, $"/api/integrations/{id}/audit", cookie)))).GetProperty("entries")[0];
        Assert.Equal(("config", "refused", false), (e.GetProperty("action").GetString(), e.GetProperty("outcome").GetString(), e.GetProperty("ok").GetBoolean()));
    }

    [Fact]
    public async Task A_proxy_that_lets_post_through_cannot_be_switched_on()
    {
        await using var db = await TestDb.CreateAsync();
        await using var app = new Server(db, DockerRead(), new FakeDockerProxy { Hardened = false });
        var c = app.Http();
        var (cookie, _) = await SignedInAsync(c, db);
        var id = await DockerId(c, cookie);
        var r = await c.SendAsync(Req(HttpMethod.Put, $"/api/integrations/{id}/config", cookie, new { level = "read" }));
        Assert.Equal(HttpStatusCode.Conflict, r.StatusCode);
        Assert.Contains("Socket-Proxy", (await Json(r)).GetProperty("error").GetString());
        Assert.Equal("off", (await Json(await c.SendAsync(Req(HttpMethod.Get, $"/api/integrations/{id}/config", cookie)))).GetProperty("level").GetString());
        var test = await Json(await c.SendAsync(Req(HttpMethod.Post, $"/api/integrations/{id}/test", cookie, new { })));
        Assert.False(test.GetProperty("ok").GetBoolean());
        Assert.Equal("notHardened", test.GetProperty("error").GetString());
    }

    [Fact]
    public async Task Changes_need_the_custom_header_and_the_same_origin()
    {
        await using var db = await TestDb.CreateAsync();
        await using var app = new Server(db, DockerRead(), new FakeDockerProxy());
        var c = app.Http();
        var (cookie, _) = await SignedInAsync(c, db);
        var id = await DockerId(c, cookie);
        var bare = new HttpRequestMessage(HttpMethod.Put, $"/api/integrations/{id}/config") { Content = System.Net.Http.Json.JsonContent.Create(new { level = "read" }) };
        bare.Headers.Add("Cookie", cookie);
        Assert.Equal(HttpStatusCode.Forbidden, (await c.SendAsync(bare)).StatusCode);
        var foreign = Req(HttpMethod.Post, $"/api/integrations/{id}/pause", cookie, new { });
        foreign.Headers.Remove("Origin"); foreign.Headers.Add("Origin", "http://evil.example");
        Assert.Equal(HttpStatusCode.Forbidden, (await c.SendAsync(foreign)).StatusCode);
    }

    [Fact]
    public async Task Check_now_is_rate_limited()
    {
        await using var db = await TestDb.CreateAsync();
        await using var app = new Server(db, DockerRead(), new FakeDockerProxy());
        var c = app.Http();
        var (cookie, _) = await SignedInAsync(c, db);
        var id = await DockerId(c, cookie);
        await c.SendAsync(Req(HttpMethod.Put, $"/api/integrations/{id}/config", cookie, new { level = "read" }));
        for (var i = 0; i < 6; i++) Assert.Equal(HttpStatusCode.OK, (await c.SendAsync(Req(HttpMethod.Post, $"/api/integrations/{id}/check", cookie, new { }))).StatusCode);
        Assert.Equal(HttpStatusCode.TooManyRequests, (await c.SendAsync(Req(HttpMethod.Post, $"/api/integrations/{id}/check", cookie, new { }))).StatusCode);
    }

    [Fact]
    public async Task A_secret_goes_in_encrypted_comes_out_never_and_is_in_no_response_or_log_line()
    {
        var log = new List<string>();
        var fake = new FakeIntegration();
        await using var db = await TestDb.CreateAsync();
        await using var app = new Server(db, new() { ["JULOS_FAKE"] = "control" }, null, fake, log);
        var c = app.Http();
        var (cookie, _) = await SignedInAsync(c, db);
        var row = await new JulOS.Backend.Data.IntegrationStore(db.Data).EnsureAsync("fake", "Fake", "server", 30, 256, null);
        await db.ExecAsync("update integrations set base_url = 'https://10.0.0.10:8006' where id = $1", row.Id);

        var texts = new List<string>();
        async Task<string> Send(HttpMethod m, string url, object? body = null) { var r = await c.SendAsync(Req(m, url, cookie, body)); var t = await r.Content.ReadAsStringAsync(); texts.Add(t); return t; }
        var put = await Send(HttpMethod.Put, $"/api/integrations/{row.Id}/config", new { level = "read", readSecret = Secret, controlSecret = Secret + "-c", tlsPin = new string('a', 64) });
        Assert.Contains("\"hasReadSecret\":true", put);
        await Send(HttpMethod.Get, "/api/integrations");
        await Send(HttpMethod.Get, $"/api/integrations/{row.Id}/config");
        await Send(HttpMethod.Get, $"/api/integrations/{row.Id}/status");
        await Send(HttpMethod.Post, $"/api/integrations/{row.Id}/check", new { });
        await Send(HttpMethod.Get, $"/api/integrations/{row.Id}/audit");
        await Send(HttpMethod.Get, "/api/integrations/audit");
        await Send(HttpMethod.Put, $"/api/integrations/{row.Id}/config", new { baseUrl = "http://10.0.0.10:8123" });        // abgelehnt (NeedsHttps)
        Assert.All(texts, t => Assert.DoesNotContain("wegwerf-http", t));
        lock (log) Assert.DoesNotContain(log, l => l.Contains("wegwerf-http"));
        Assert.Contains(log, l => l.Contains("Integration geändert"));
        Assert.DoesNotContain("wegwerf-http", System.Text.Encoding.UTF8.GetString(await db.ScalarAsync<byte[]>("select secret from integration_secrets where purpose = 'read'")));
    }

    [Fact]
    public async Task Caddy_and_ddns_appear_as_read_only_entries_when_their_switches_are_on()
    {
        await using var db = await TestDb.CreateAsync();
        await using var app = new Server(db, new() { ["JULOS_CADDY"] = "read", ["JULOS_DDNS"] = "read" });
        var c = app.Http();
        var (cookie, _) = await SignedInAsync(c, db);
        var list = (await Json(await c.SendAsync(Req(HttpMethod.Get, "/api/integrations", cookie)))).GetProperty("integrations").EnumerateArray().ToArray();
        Assert.Equal(new[] { "caddy", "ddns" }, list.Select(i => i.GetProperty("id").GetString()));
        Assert.All(list, i => Assert.Equal(("server", true), (i.GetProperty("source").GetString(), i.GetProperty("virtual").GetBoolean())));
        var s = await c.SendAsync(Req(HttpMethod.Get, "/api/integrations/caddy/status", cookie));
        Assert.Equal(HttpStatusCode.OK, s.StatusCode);
        Assert.Equal("unknown", (await Json(s)).GetProperty("state").GetString());                  // keine Admin-API eingestellt: derselbe Zustand wie im Caddy-Fenster
        Assert.Equal(HttpStatusCode.Conflict, (await c.SendAsync(Req(HttpMethod.Post, "/api/integrations/ddns/pause", cookie, new { }))).StatusCode);
        // das vorhandene Verhalten bleibt: die alten Wege antworten wie vorher
        Assert.Equal("read", (await Json(await c.SendAsync(Req(HttpMethod.Get, "/api/modules", cookie)))).GetProperty("caddy").GetString());
    }
}

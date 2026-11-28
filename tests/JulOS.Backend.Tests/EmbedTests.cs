using System.Net;
using System.Text;
using JulOS.Backend.Logic;
using static JulOS.Backend.Tests.ApiKit;

namespace JulOS.Backend.Tests;

/// <summary>Apps der Familie im Fenster von JulOS (docs/SHELL-UMBAU.md Punkt 14): Zustimmung aus about, gemerkt bis zur naechsten Version, frame-src genau fuer diese Apps.</summary>
public sealed class EmbedTests
{
    private static readonly DateTimeOffset T0 = new(2026, 11, 28, 12, 0, 0, TimeSpan.Zero);
    private static byte[] B(string s) => Encoding.UTF8.GetBytes(s);

    [Fact]
    public void About_says_yes_only_with_embed_hub_true_and_a_version()
    {
        Assert.Equal(("1.4.2", true), EmbedRules.ReadAbout(B("""{"version":"1.4.2","embed":{"hub":true},"name":"Notes"}""")));
        Assert.Equal(("1.4.2", false), EmbedRules.ReadAbout(B("""{"version":"1.4.2","embed":{"hub":false}}""")));
        Assert.Equal(("1.4.2", false), EmbedRules.ReadAbout(B("""{"version":"1.4.2"}""")));                        // fehlt das Feld: nein
        Assert.Equal(("1.4.2", false), EmbedRules.ReadAbout(B("""{"version":"1.4.2","embed":{"hub":"true"}}""")));   // nur das echte true zaehlt
        Assert.Equal(("1.4.2", false), EmbedRules.ReadAbout(B("""{"version":"1.4.2","embed":true}""")));
        foreach (var bad in new[] { "", "[]", "{}", """{"version":""}""", """{"version":1}""", "{" + "\"version\":\"" + new string('1', 65) + "\"}", "kein json" })
            Assert.Null(EmbedRules.ReadAbout(B(bad)));
    }

    [Fact]
    public void A_yes_holds_until_the_version_changes_and_a_no_of_the_same_version_may_still_become_a_yes()
    {
        var first = EmbedRules.Decide(null, "1.0", true, T0);
        Assert.Equal(new EmbedConsent("1.0", true, T0), first);
        Assert.True(EmbedRules.Decide(first, "1.0", false, T0.AddMinutes(5)).Hub);                 // dieselbe Version: die Zustimmung bleibt
        Assert.False(EmbedRules.Decide(first, "1.1", false, T0.AddMinutes(5)).Hub);                // neue Version: die neue Antwort
        var no = EmbedRules.Decide(null, "2.0", false, T0);
        Assert.True(EmbedRules.Decide(no, "2.0", true, T0.AddMinutes(5)).Hub);                     // die App wurde mit dem Hub verbunden (base 0.4.4)
        Assert.Equal(T0.AddMinutes(5), EmbedRules.Decide(first, "1.0", true, T0.AddMinutes(5)).CheckedAt);
    }

    [Fact]
    public void Frame_src_lists_exactly_the_enabled_apps_with_consent()
    {
        Guid a = Guid.NewGuid(), b = Guid.NewGuid(), c = Guid.NewGuid(), d = Guid.NewGuid();
        var consents = new Dictionary<Guid, EmbedConsent> { [a] = new("1", true, T0), [b] = new("1", false, T0), [c] = new("1", true, T0), [d] = new("1", true, T0) };
        var apps = new (Guid, bool, string?)[] { (a, true, "https://notes.example.com"), (b, true, "https://money.example.com"), (c, false, "https://off.example.com"), (d, true, null), (Guid.NewGuid(), true, "https://new.example.com") };
        var origins = EmbedRules.FrameOrigins(apps, consents);
        Assert.Equal(["https://notes.example.com"], origins);
        Assert.Equal("frame-src https://notes.example.com", EmbedRules.FrameSrc(origins));
        Assert.Equal("frame-src 'none'", EmbedRules.FrameSrc([]));
        Assert.Equal("https://notes.example.com:8443", EmbedRules.Origin(["https://notes.example.com:8443/auth/cb?x=1"]));
        Assert.Null(EmbedRules.Origin(["ftp://x.example/cb"]));
        Assert.Null(EmbedRules.Origin([]));
    }

    /// <summary>Eine App, die ihr about-Dokument mit einer einstellbaren Antwort liefert, und zaehlt, wie oft gefragt wurde</summary>
    private sealed class FakeAbout : HttpMessageHandler
    {
        public string Body = """{"version":"1.0","embed":{"hub":true}}""";
        public int Calls;
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            Interlocked.Increment(ref Calls);
            Assert.Equal("/api/about", request.RequestUri!.AbsolutePath);
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(Body, Encoding.UTF8, "application/json") });
        }
    }

    [Fact]
    public async Task The_server_reads_about_remembers_the_answer_and_names_only_consenting_apps_in_frame_src()
    {
        await using var rig = await OidcRig.CreateAsync();
        var ct = TestContext.Current.CancellationToken;
        var about = new FakeAbout();
        rig.Outbound.Create = _ => new HttpClient(about, disposeHandler: false);
        Assert.Contains("frame-src 'none'", Csp(await rig.Http.SendAsync(Req(HttpMethod.Get, "/", null), ct)));

        var notes = await rig.AddAppAsync("Notes", redirects: ["https://notes.example.com/auth/cb"]);
        var family = await Json(await rig.Http.SendAsync(Req(HttpMethod.Get, "/api/apps/family", rig.Cookie), ct));
        Assert.True(family.GetProperty("apps")[0].GetProperty("embed").GetBoolean());
        Assert.Contains("frame-src https://notes.example.com", Csp(await rig.Http.SendAsync(Req(HttpMethod.Get, "/", null), ct)));
        Assert.Contains("\"1.0\"", await rig.Db.ScalarAsync<string>("select value::text from instance_settings where key = 'family.embed'"));

        // innerhalb von 5 Minuten wird nicht neu gefragt
        var calls = about.Calls;
        await rig.Http.SendAsync(Req(HttpMethod.Get, "/api/apps/family", rig.Cookie), ct);
        Assert.Equal(calls, about.Calls);

        // gesperrt: sofort nicht mehr in frame-src, auch ohne neues about
        Assert.Equal(HttpStatusCode.OK, (await rig.Http.SendAsync(Req(HttpMethod.Put, $"/api/security/oidc/apps/{notes.Id}/enabled", rig.Cookie, new { enabled = false }), ct)).StatusCode);
        Assert.Contains("frame-src 'none'", Csp(await rig.Http.SendAsync(Req(HttpMethod.Get, "/", null), ct)));
    }

    private static string Csp(HttpResponseMessage r) => r.Headers.GetValues("Content-Security-Policy").Single();
}

using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using JulOS.Backend.Data;
using JulOS.Backend.Logic;
using JulOS.Backend.Services;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;

namespace JulOS.Backend.Tests;

/// <summary>
/// Meldungen von Apps (docs/SCOPE-HUB.md Teil d, <c>POST /api/apps/notify</c>): durch die echte Middleware und Datenbank, mit einem Fake-Push-Dienst. Geprueft wird, was schuetzt: das Recht notify, nur
/// Personen mit einer Rolle in DIESER App, die Grenzen (App, Person, Kennung), die Ruhezeit, die Wahl je Person und dass im Verlauf nie ein Text steht.
/// </summary>
public sealed partial class AgentLinkTests
{
    private sealed class FakePush : HttpMessageHandler
    {
        public List<Uri> Calls { get; } = [];
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            lock (Calls) Calls.Add(request.RequestUri!);
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.Created));
        }
        public int To(string endpoint) { lock (Calls) return Calls.Count(c => c.ToString() == endpoint); }
    }

    private sealed record NotifyRig(Server App, HttpClient Http, string Cookie, Guid Owner, Guid Second, Guid AppId, string Key, Guid OidcApp, FakePush Push, ShiftTime Time, TestDb Db, string OwnerEndpoint, string SecondEndpoint) : IAsyncDisposable
    {
        public ValueTask DisposeAsync() => App.DisposeAsync();
    }

    private static string NewEndpoint() => "https://push.example.test/v2/" + Guid.NewGuid().ToString("N");

    private static async Task<NotifyRig> NotifyRigAsync(TestDb db, params string[] scopes)
    {
        var push = new FakePush();
        var time = new ShiftTime();
        var app = new Server(db, s =>
        {
            s.AddSingleton<TimeProvider>(time);
            s.AddSingleton(sp => new PushService(sp.GetRequiredService<PushStore>(), new HttpClient(push), sp.GetRequiredService<HitCounter>(), sp.GetRequiredService<TimeProvider>(), NullLogger<PushService>.Instance));
        }, McpEnv);
        var c = app.Http();
        var (cookie, owner) = await SignedInAsync(c, db);
        var second = await db.ScalarAsync<Guid>("insert into users (name, password_hash, totp_secret, totp_confirmed) values ('zweite', 'x', 'x', true) returning id");
        await McpAdmin(c, cookie, HttpMethod.Get, "/api/push/key");         // legt das VAPID-Paar an
        var store = app.Services.GetRequiredService<PushStore>();
        string Device(Guid user)
        {
            using var k = ECDiffieHellman.Create(ECCurve.NamedCurves.nistP256);
            var p = k.ExportParameters(true);
            byte[] Pad(byte[] b) => b.Length == 32 ? b : [.. new byte[32 - b.Length], .. b];
            var endpoint = NewEndpoint();
            store.SubscribeAsync(user, endpoint, [4, .. Pad(p.Q.X!), .. Pad(p.Q.Y!)], RandomNumberGenerator.GetBytes(16), "Handy", "https://julos.example", CancellationToken.None).GetAwaiter().GetResult();
            return endpoint;
        }
        var ownerEndpoint = Device(owner);
        var secondEndpoint = Device(second);
        var apps = app.Services.GetRequiredService<AiAppStore>();
        var (made, key) = await apps.CreateAsync("Calendar", ["codex"], null, null, 30, false, scopes, TestContext.Current.CancellationToken);
        var oidc = await db.ScalarAsync<Guid>("insert into oidc_apps (name, client_id, secret_hash, redirect_uris, roles) values ('Calendar', 'cid-cal', 'x', array['https://app.example/cb'], array['member','viewer']) returning id");
        await app.Services.GetRequiredService<AppLinkStore>().SaveAsync("https://app.example", "Calendar", made!.Id, oidc, "https://app.example/cb", ct: TestContext.Current.CancellationToken);
        await db.ExecAsync("insert into oidc_roles (app_id, user_id, role) values ($1, $2, 'member'), ($1, $3, 'member')", oidc, owner, second);
        return new NotifyRig(app, c, cookie, owner, second, made.Id, key!, oidc, push, time, db, ownerEndpoint, secondEndpoint);
    }

    private static async Task<(HttpStatusCode Status, JsonElement Body)> Notify(NotifyRig r, object body, string? key = null)
    {
        var req = new HttpRequestMessage(HttpMethod.Post, "/api/apps/notify") { Content = JsonContent.Create(body) };
        req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", key ?? r.Key);
        var res = await r.Http.SendAsync(req, TestContext.Current.CancellationToken);
        var raw = await res.Content.ReadAsStringAsync(TestContext.Current.CancellationToken);
        return (res.StatusCode, raw.Length > 0 ? JsonDocument.Parse(raw).RootElement.Clone() : default);
    }

    private static object Msg(string title = "Gießen", string? body = "Heute fällig", object? audience = null, string? dedupe = null, string? href = "/t/7") =>
        new { title, body, href, audience = audience ?? new { role = "member" }, dedupe };

    private static string DeliveredTo(JsonElement body, Guid person) =>
        body.GetProperty("results").EnumerateArray().First(x => x.GetProperty("person").GetString() == person.ToString()).GetProperty("delivered").GetString()!;

    [Fact]
    public async Task The_notify_door_needs_a_key_with_the_scope_notify_and_checks_the_message()
    {
        await using var db = await TestDb.CreateAsync();
        await using var r = await NotifyRigAsync(db, "notify");
        var noScope = await db.ScalarAsync<string>("select 1::text");        // Platzhalter, damit der Aufbau gleich bleibt
        var (_, otherKey) = await r.App.Services.GetRequiredService<AiAppStore>().CreateAsync("Nur KI", ["codex"], null, null, 30, false, ["ai"], TestContext.Current.CancellationToken);
        var denied = await Notify(r, Msg(), otherKey);
        Assert.Equal(HttpStatusCode.Forbidden, denied.Status);
        Assert.Equal("scope_missing", denied.Body.GetProperty("error").GetProperty("code").GetString());
        Assert.Equal(HttpStatusCode.Unauthorized, (await Notify(r, Msg(), "jos_ai_falsch")).Status);
        var noKey = await r.Http.PostAsJsonAsync("/api/apps/notify", Msg(), TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.Unauthorized, noKey.StatusCode);
        // das Cookie der Sitzung ist hier kein Zugang
        var cookieOnly = new HttpRequestMessage(HttpMethod.Post, "/api/apps/notify") { Content = JsonContent.Create(Msg()) };
        cookieOnly.Headers.Add("Cookie", r.Cookie); cookieOnly.Headers.Add("X-JulOS", "1"); cookieOnly.Headers.Add("Origin", "http://localhost");
        Assert.Equal(HttpStatusCode.Unauthorized, (await r.Http.SendAsync(cookieOnly, TestContext.Current.CancellationToken)).StatusCode);

        foreach (var bad in new object[]
        {
            Msg(title: ""), Msg(title: new string('t', 61)), Msg(body: new string('b', 201)), Msg(href: "https://evil.example/x"), Msg(href: "//evil.example"), Msg(href: "t/7"),
            new { title = "x", audience = new { } }, new { title = "x", audience = new { person = Guid.NewGuid(), role = "member" } }, new { title = "x", audience = new { person = "nicht-eine-guid" } },
        })
        {
            var (status, body) = await Notify(r, bad);
            Assert.Equal(HttpStatusCode.BadRequest, status);
            Assert.NotEqual("", body.GetProperty("error").GetProperty("code").GetString());
        }
        Assert.Empty(r.Push.Calls);                                           // nichts davon hat etwas gesendet
        Assert.NotNull(noScope);
    }

    [Fact]
    public async Task A_role_reaches_only_the_people_with_that_role_in_this_app_and_a_person_must_hold_a_role_here()
    {
        await using var db = await TestDb.CreateAsync();
        await using var r = await NotifyRigAsync(db, "notify");
        // der Zweite hat in dieser App nur die Rolle viewer, in einer anderen App member; der Eigentuemer ist member hier
        await db.ExecAsync("update oidc_roles set role = 'viewer' where user_id = $1", r.Second);
        var other = await db.ScalarAsync<Guid>("insert into oidc_apps (name, client_id, secret_hash, redirect_uris, roles) values ('Andere', 'cid-other', 'x', array['https://other.example/cb'], array['member']) returning id");
        await db.ExecAsync("insert into oidc_roles (app_id, user_id, role) values ($1, $2, 'member')", other, r.Second);

        var (status, body) = await Notify(r, Msg(audience: new { role = "member" }));
        Assert.Equal(HttpStatusCode.OK, status);
        Assert.Equal([r.Owner.ToString()], body.GetProperty("results").EnumerateArray().Select(x => x.GetProperty("person").GetString()).ToArray());
        Assert.Equal(1, r.Push.To(r.OwnerEndpoint));
        Assert.Equal(0, r.Push.To(r.SecondEndpoint));

        // eine Person: nur mit einer Rolle in dieser App; mit der Kennung einer Person ohne Rolle hier kommt nichts an, auch mit Rolle in einer anderen App
        var third = await db.ScalarAsync<Guid>("insert into users (name, password_hash, totp_secret, totp_confirmed) values ('dritte', 'x', 'x', true) returning id");
        var none = await Notify(r, Msg(audience: new { person = third }));
        Assert.Equal(HttpStatusCode.OK, none.Status);
        Assert.Equal("no_recipient", none.Body.GetProperty("dropped").GetString());
        var viewer = await Notify(r, Msg(title: "Zweite", audience: new { person = r.Second }));
        Assert.Equal("hub", DeliveredTo(viewer.Body, r.Second));                       // viewer ist auch eine Rolle in dieser App
        // eine Rolle, die es hier nicht gibt, erreicht niemanden; "alle" gibt es nicht
        Assert.Equal("no_recipient", (await Notify(r, Msg(audience: new { role = "admin" }))).Body.GetProperty("dropped").GetString());
        Assert.Equal(HttpStatusCode.BadRequest, (await Notify(r, Msg(audience: new { role = "*" }))).Status);
    }

    [Fact]
    public async Task The_limits_hold_twenty_per_app_five_per_person_the_same_dedupe_for_30_minutes()
    {
        await using var db = await TestDb.CreateAsync();
        await using var r = await NotifyRigAsync(db, "notify");
        // dieselbe Kennung: das zweite Mal verworfen, nach 30 Minuten wieder durch
        var first = await Notify(r, Msg(dedupe: "plants-1", audience: new { person = r.Owner }));
        Assert.Equal("hub", DeliveredTo(first.Body, r.Owner));
        var again = await Notify(r, Msg(dedupe: "plants-1", audience: new { person = r.Owner }));
        Assert.Equal("duplicate", again.Body.GetProperty("dropped").GetString());
        Assert.Equal(1, r.Push.To(r.OwnerEndpoint));
        r.Time.Offset += TimeSpan.FromMinutes(31);
        Assert.Equal("hub", DeliveredTo((await Notify(r, Msg(dedupe: "plants-1", audience: new { person = r.Owner }))).Body, r.Owner));
        Assert.Equal(2, r.Push.To(r.OwnerEndpoint));

        // fuenf je Person und Stunde: die sechste kommt nicht an (die zwei oben zaehlen mit)
        for (var i = 0; i < 3; i++) Assert.Equal("hub", DeliveredTo((await Notify(r, Msg(title: "n" + i, audience: new { person = r.Owner }))).Body, r.Owner));
        Assert.Equal("limit", DeliveredTo((await Notify(r, Msg(title: "sechste", audience: new { person = r.Owner }))).Body, r.Owner));
        Assert.Equal(5, r.Push.To(r.OwnerEndpoint));
        // eine andere Person ist davon nicht betroffen
        Assert.Equal("hub", DeliveredTo((await Notify(r, Msg(audience: new { person = r.Second }))).Body, r.Second));

        // zwanzig Meldungen je App und Stunde: danach 429, bis die Stunde um ist
        var sent = 8;                                                                  // so viele Aufrufe gab es bisher (ohne den verworfenen)
        HttpStatusCode last = HttpStatusCode.OK;
        for (; sent < NotifyRules.PerAppPerHour + 2; sent++) last = (await Notify(r, Msg(title: "m" + sent, audience: new { person = r.Second }))).Status;
        Assert.Equal(HttpStatusCode.TooManyRequests, last);
        r.Time.Offset += TimeSpan.FromMinutes(61);
        Assert.Equal(HttpStatusCode.OK, (await Notify(r, Msg(title: "wieder", audience: new { person = r.Second }))).Status);
    }

    [Fact]
    public async Task A_dropped_call_does_not_burn_the_dedupe_key_only_a_delivery_does_and_the_memory_is_capped_and_purged()
    {
        await using var db = await TestDb.CreateAsync();
        await using var r = await NotifyRigAsync(db, "notify");
        // niemand erreicht (Rolle gibt es hier nicht): verworfen, die Kennung bleibt frei
        Assert.Equal("no_recipient", (await Notify(r, Msg(audience: new { role = "admin" }, dedupe: "k1"))).Body.GetProperty("dropped").GetString());
        Assert.Equal("no_recipient", (await Notify(r, Msg(audience: new { role = "admin" }, dedupe: "k1"))).Body.GetProperty("dropped").GetString());      // nicht "duplicate"
        // zugestellt: jetzt ist sie belegt
        Assert.Equal("hub", DeliveredTo((await Notify(r, Msg(dedupe: "k2", audience: new { person = r.Owner }))).Body, r.Owner));
        Assert.Equal("duplicate", (await Notify(r, Msg(dedupe: "k2", audience: new { person = r.Owner }))).Body.GetProperty("dropped").GetString());
        // die Grenze der App (429) verbraucht sie nicht: nach der Stunde kommt dieselbe Kennung durch
        for (var i = 0; i < NotifyRules.PerAppPerHour + 2; i++) await Notify(r, Msg(title: "f" + i, audience: new { person = r.Second }));
        Assert.Equal(HttpStatusCode.TooManyRequests, (await Notify(r, Msg(dedupe: "k3", audience: new { person = r.Second }))).Status);
        r.Time.Offset += TimeSpan.FromMinutes(61);
        Assert.Equal("hub", DeliveredTo((await Notify(r, Msg(dedupe: "k3", audience: new { person = r.Second }))).Body, r.Second));

        // der Speicher: hoechstens 2000 je App (der aelteste geht zuerst), Abgelaufenes geht bei jedem Aufruf
        var time = new ManualTime(DateTimeOffset.UtcNow);
        var d = new NotifyDedupe(time);
        var app = Guid.NewGuid();
        for (var i = 0; i < NotifyDedupe.MaxPerApp + 50; i++) { d.Record(app, "role=x", "k" + i); time.Advance(TimeSpan.FromMilliseconds(1)); }
        Assert.Equal(NotifyDedupe.MaxPerApp, d.Count(app));
        Assert.False(d.Seen(app, "role=x", "k0"));                                                     // der aelteste ist raus
        Assert.True(d.Seen(app, "role=x", "k" + (NotifyDedupe.MaxPerApp + 49)));
        time.Advance(TimeSpan.FromMinutes(31));
        Assert.False(d.Seen(app, "role=x", "k" + (NotifyDedupe.MaxPerApp + 49)));                     // abgelaufen
        Assert.Equal(0, d.Count(app));
        Assert.Equal(1, new NotifyDedupe(time).Count(Guid.NewGuid()) + 1);
    }

    [Fact]
    public async Task A_message_dropped_for_quiet_hours_does_not_count_against_the_limit_of_the_person()
    {
        await using var db = await TestDb.CreateAsync();
        await using var r = await NotifyRigAsync(db, "notify");
        var store = r.App.Services.GetRequiredService<PushStore>();
        var hour = r.Time.GetUtcNow().Hour;
        await store.SaveSettingsAsync(r.Second, new AlertSettings(Quiet: true, QuietFrom: hour, QuietTo: (hour + 2) % 24, ZoneOffset: 0).Clamped(), TestContext.Current.CancellationToken);
        for (var i = 0; i < NotifyRules.PerPersonPerHour + 3; i++)
            Assert.Equal("quiet", DeliveredTo((await Notify(r, Msg(title: "q" + i, audience: new { person = r.Second }))).Body, r.Second));       // nie "limit"
        await store.SaveSettingsAsync(r.Second, new AlertSettings().Clamped(), TestContext.Current.CancellationToken);                           // die Ruhezeit ist vorbei
        for (var i = 0; i < NotifyRules.PerPersonPerHour; i++)
            Assert.Equal("hub", DeliveredTo((await Notify(r, Msg(title: "h" + i, audience: new { person = r.Second }))).Body, r.Second));       // alle fuenf kommen an
        Assert.Equal("limit", DeliveredTo((await Notify(r, Msg(title: "zu viel", audience: new { person = r.Second }))).Body, r.Second));
    }

    [Fact]
    public async Task Quiet_hours_of_the_person_are_respected()
    {
        await using var db = await TestDb.CreateAsync();
        await using var r = await NotifyRigAsync(db, "notify");
        var hour = r.Time.GetUtcNow().Hour;
        await r.App.Services.GetRequiredService<PushStore>().SaveSettingsAsync(r.Second, new AlertSettings(Quiet: true, QuietFrom: hour, QuietTo: (hour + 2) % 24, ZoneOffset: 0).Clamped(), TestContext.Current.CancellationToken);
        var (_, body) = await Notify(r, Msg());
        Assert.Equal("hub", DeliveredTo(body, r.Owner));
        Assert.Equal("quiet", DeliveredTo(body, r.Second));
        Assert.Equal(0, r.Push.To(r.SecondEndpoint));
    }

    [Fact]
    public async Task Each_person_chooses_per_app_and_a_person_who_chose_the_app_itself_gets_nothing_from_JulOS_and_the_app_is_told()
    {
        await using var db = await TestDb.CreateAsync();
        await using var r = await NotifyRigAsync(db, "notify");
        // die Liste der Einstellungen: die App mit der Vorgabe hub
        var list = await Json(await McpAdmin(r.Http, r.Cookie, HttpMethod.Get, "/api/apps/notify"));
        var entry = Assert.Single(list.GetProperty("apps").EnumerateArray());
        Assert.Equal("Calendar", entry.GetProperty("name").GetString());
        Assert.Equal("hub", entry.GetProperty("choice").GetString());
        Assert.Equal(r.AppId, entry.GetProperty("id").GetGuid());

        // der Eigentuemer waehlt die App selbst; der Zweite bleibt bei hub
        Assert.Equal(HttpStatusCode.NoContent, (await McpAdmin(r.Http, r.Cookie, HttpMethod.Put, $"/api/apps/notify/{r.AppId}", new { choice = "app" })).StatusCode);
        var (_, body) = await Notify(r, Msg());
        Assert.Equal("app", DeliveredTo(body, r.Owner));
        Assert.Equal("hub", DeliveredTo(body, r.Second));
        Assert.Equal(0, r.Push.To(r.OwnerEndpoint));
        Assert.Equal(1, r.Push.To(r.SecondEndpoint));
        Assert.Equal("app", (await Json(await McpAdmin(r.Http, r.Cookie, HttpMethod.Get, "/api/apps/notify"))).GetProperty("apps")[0].GetProperty("choice").GetString());

        // zurueck auf JulOS; falsche Wahl und fremde App werden abgelehnt
        Assert.Equal(HttpStatusCode.NoContent, (await McpAdmin(r.Http, r.Cookie, HttpMethod.Put, $"/api/apps/notify/{r.AppId}", new { choice = "hub" })).StatusCode);
        Assert.Equal("hub", DeliveredTo((await Notify(r, Msg(title: "wieder"))).Body, r.Owner));
        Assert.Equal(HttpStatusCode.BadRequest, (await McpAdmin(r.Http, r.Cookie, HttpMethod.Put, $"/api/apps/notify/{r.AppId}", new { choice = "alle" })).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await McpAdmin(r.Http, r.Cookie, HttpMethod.Put, $"/api/apps/notify/{Guid.NewGuid()}", new { choice = "app" })).StatusCode);
        // die Einstellungen brauchen die Sitzung
        Assert.Equal(HttpStatusCode.Unauthorized, (await r.Http.GetAsync("/api/apps/notify", TestContext.Current.CancellationToken)).StatusCode);
    }

    [Fact]
    public async Task The_history_has_a_line_per_message_sent_or_dropped_and_never_the_text_and_the_app_name_comes_first()
    {
        await using var db = await TestDb.CreateAsync();
        await using var r = await NotifyRigAsync(db, "notify");
        const string secret = "Geheimer-Titel-4711";
        await Notify(r, Msg(title: secret, body: "Geheimer-Text-0815", dedupe: "d1"));
        await Notify(r, Msg(title: secret, body: "Geheimer-Text-0815", dedupe: "d1"));                 // verworfen
        var rows = await db.ScalarAsync<string>("select string_agg(event || '|' || coalesce(detail, ''), E'\\n' order by id) from security_audit where event = 'app.notify'");
        Assert.Contains("app:Calendar", await db.ScalarAsync<string>("select string_agg(user_name, ',') from security_audit where event = 'app.notify'"));
        Assert.Contains("sent role=member", rows);
        Assert.Contains("dropped:duplicate role=member", rows);
        Assert.DoesNotContain("Geheimer", rows);
        Assert.DoesNotContain("4711", rows);
        // der Name der App steht vor dem Titel, in der Nachricht an das Geraet (der Dienst sieht nur verschluesselte Bytes; die Regel ist rein)
        Assert.Equal("Calendar: Gießen", NotifyRules.Title("Calendar", "Gießen"));
        Assert.Equal("https://app.example/t/7", NotifyRules.Join("https://app.example/", "/t/7"));
    }
}

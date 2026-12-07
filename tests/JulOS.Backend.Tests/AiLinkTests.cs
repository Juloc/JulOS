using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using JulOS.Backend.Logic;
using JulOS.Frontend.Link;
using Microsoft.Extensions.DependencyInjection;
using static JulOS.Backend.Tests.ApiKit;
using static JulOS.Backend.Tests.AppLinkTests;

namespace JulOS.Backend.Tests;

/// <summary>
/// JulOS und die KI-App (docs/AI-APP-PLAN.md A4), mit einer KI-App im Speicher (kein Netz): Verbinden von JulOS aus (Adresse, state, iss, Sitzung, Schluessel verschluesselt), eine App bei JulOS mit KI verbinden legt ihren
/// Eintrag in der KI-App an und liefert ai:{base,key}, Zurueckrollen wenn die KI-App ausfaellt, Entkoppeln entfernt den Eintrag, ohne Verbindung bleibt alles wie es war.
/// </summary>
public sealed class AiLinkTests
{
    private const string AiAddress = "http://ai.localhost:18094";
    private const string ManageKey = "jos_ai_fake-manage-key-0123456789abcdef";

    /// <summary>Die KI-App im Speicher: Austausch, Eintraege (/api/system/apps), Entkoppeln. Zeichnet auf, was JulOS ihr schickt.</summary>
    private sealed class FakeAi : HttpMessageHandler
    {
        public string? ExpectedCode, ExpectedReturn; public string? Challenge;
        public readonly Dictionary<Guid, (string Name, string Key)> Entries = [];
        public readonly List<string> Calls = [];
        public bool Fail;
        public string? LastAuth;
        public bool Unlinked;

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage req, CancellationToken ct)
        {
            var path = req.RequestUri!.AbsolutePath; var method = req.Method.Method;
            Calls.Add(method + " " + path);
            LastAuth = req.Headers.Authorization?.ToString();
            var body = req.Content is null ? "" : await req.Content.ReadAsStringAsync(ct);
            HttpResponseMessage Json(HttpStatusCode s, object o) => new(s) { Content = JsonContent.Create(o) };
            if (path == "/api/connect/token")
            {
                using var d = JsonDocument.Parse(body);
                var ok = d.RootElement.GetProperty("code").GetString() == ExpectedCode && d.RootElement.GetProperty("return").GetString() == ExpectedReturn
                    && OidcRules.S256(d.RootElement.GetProperty("code_verifier").GetString()!) == Challenge;
                return ok ? Json(HttpStatusCode.OK, new { appId = Guid.NewGuid(), scopes = new[] { "apps.manage" }, key = ManageKey, @base = AiAddress, signin = (object?)null }) : Json(HttpStatusCode.BadRequest, new { error = new { code = "invalid_grant" } });
            }
            if (path == "/api/connect/me" && method == "DELETE") { Unlinked = true; return new(LastAuth == "Bearer " + ManageKey ? HttpStatusCode.NoContent : HttpStatusCode.Unauthorized); }
            if (!path.StartsWith("/api/system/apps") || LastAuth != "Bearer " + ManageKey) return new(HttpStatusCode.Unauthorized);
            if (Fail) return new(HttpStatusCode.InternalServerError);
            using var doc = body.Length > 0 ? JsonDocument.Parse(body) : null;
            if (method == "POST")
            {
                var name = doc!.RootElement.GetProperty("name").GetString()!;
                if (Entries.Values.Any(e => e.Name.Equals(name, StringComparison.OrdinalIgnoreCase))) return new(HttpStatusCode.Conflict);
                var id = Guid.NewGuid(); var key = "jos_ai_remote-" + Guid.NewGuid().ToString("N");
                Entries[id] = (name, key);
                Bodies.Add(body);
                return Json(HttpStatusCode.Created, new { id, name, key });
            }
            var target = Guid.Parse(path[(path.LastIndexOf('/') + 1)..]);
            if (!Entries.ContainsKey(target)) return new(HttpStatusCode.NotFound);
            if (method == "DELETE") { Entries.Remove(target); return new(HttpStatusCode.NoContent); }
            Bodies.Add(body);
            Entries[target] = (doc!.RootElement.GetProperty("name").GetString()!, Entries[target].Key);
            return new(HttpStatusCode.NoContent);
        }

        public readonly List<string> Bodies = [];
    }

    private static async Task<(OidcRig Rig, FakeAi Ai)> StartAsync()
    {
        var rig = await AppLinkTests.Start();
        var ai = new FakeAi();
        rig.Outbound.Create = _ => new HttpClient(ai, disposeHandler: false);
        return (rig, ai);
    }

    private static Task<HttpResponseMessage> Start(OidcRig rig, string url, string? inner = null, bool priv = false) =>
        rig.Http.SendAsync(Req(HttpMethod.Post, "/api/ai/link/start", rig.Cookie, new { url, inner, @private = priv }), TestContext.Current.CancellationToken);

    /// <summary>Verbinden von JulOS aus: Start (mit frischer Freigabe), die Adresse der KI-App, und der Rueckweg mit dem Code. Gibt die Antwort des Rueckwegs.</summary>
    private static async Task<HttpResponseMessage> LinkAiAsync(OidcRig rig, FakeAi ai, string? iss = AiAddress, string? stateOverride = null, string? cookie = null)
    {
        await Fresh(rig, true);
        var start = await Start(rig, AiAddress);
        Assert.Equal(HttpStatusCode.OK, start.StatusCode);
        var loc = new Uri((await Json(start)).GetProperty("location").GetString()!);
        var q = System.Web.HttpUtility.ParseQueryString(loc.Query);
        Assert.Equal("http://ai.localhost:18094/connect", loc.GetLeftPart(UriPartial.Path));
        Assert.Equal("apps.manage", q["want"]); Assert.Equal("S256", q["code_challenge_method"]); Assert.Equal("JulOS", q["app"]);
        Assert.Equal("http://localhost/settings/ai/link-return", q["return"]);
        ai.ExpectedCode = "code-" + Guid.NewGuid().ToString("N"); ai.ExpectedReturn = q["return"]; ai.Challenge = q["code_challenge"];
        var url = $"/settings/ai/link-return?code={ai.ExpectedCode}&state={Uri.EscapeDataString(stateOverride ?? q["state"]!)}&iss={Uri.EscapeDataString(iss ?? "")}&jb=1";
        var back = new HttpRequestMessage(HttpMethod.Get, url);
        back.Headers.Add("Cookie", cookie ?? rig.Cookie);
        return await rig.Http.SendAsync(back, TestContext.Current.CancellationToken);
    }

    private static async Task<string> Body(HttpResponseMessage r) => await r.Content.ReadAsStringAsync(TestContext.Current.CancellationToken);

    // ---------------------------------------------------------------- JulOS verbindet sich mit der KI-App

    [Fact]
    public async Task The_start_needs_a_session_and_a_fresh_proof_and_checks_the_address()
    {
        // ein JulOS im Internet (kein Entwicklungsaussteller): dort gelten die strengen Regeln (in der Entwicklung sind Loopback und lokales Netz erlaubt)
        await using var rig = await OidcRig.CreateAsync(publicUrl: "https://julos.example");
        Assert.True(JulOS.Frontend.Auth.StepUpPolicy.Requires("POST", "/api/ai/link/start")); Assert.True(JulOS.Frontend.Auth.StepUpPolicy.Requires("DELETE", "/api/ai/link"));
        Assert.Equal(HttpStatusCode.Unauthorized, (await rig.Http.SendAsync(Req(HttpMethod.Post, "/api/ai/link/start", null, new { url = AiAddress }), TestContext.Current.CancellationToken)).StatusCode);
        await Fresh(rig, true);
        foreach (var bad in new[] { "", "http://ai.example.com", "https://ai.example.com/path", "https://ai.example.com?x=1", "https://user:pw@ai.example.com", "https://169.254.169.254", "javascript:alert(1)" })
            Assert.Equal(HttpStatusCode.BadRequest, (await Start(rig, bad)).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await Start(rig, "https://192.168.1.50")).StatusCode);                 // lokales Netz ohne den Haken
        Assert.Equal(HttpStatusCode.OK, (await Start(rig, "https://192.168.1.50", priv: true)).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await Start(rig, "https://ai.example.com", inner: "https://10.0.0.5:8080")).StatusCode);   // innere Adresse: dieselben Regeln
        Assert.Equal(HttpStatusCode.OK, (await Start(rig, "https://ai.example.com", inner: "https://10.0.0.5:8080", priv: true)).StatusCode);
    }

    [Fact]
    public async Task An_inner_address_may_be_http_only_with_the_tick_and_only_into_the_local_network_or_this_machine()
    {
        await using var rig = await OidcRig.CreateAsync(publicUrl: "https://julos.example");
        await Fresh(rig, true);

        // die innere Adresse darf http sein: nur mit dem Haken und nur ins lokale Netz oder auf diesen Rechner (die oeffentliche Adresse bleibt https)
        foreach (var good in new[] { "http://10.0.0.5:8080", "http://172.18.0.3:8080", "http://192.168.1.7", "http://127.0.0.1:18094", "http://ai:8080", "http://ai.local:8080" })
            Assert.Equal(HttpStatusCode.OK, (await Start(rig, "https://ai.example.com", inner: good, priv: true)).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await Start(rig, "https://ai.example.com", inner: "http://ai:8080", priv: false)).StatusCode);                  // ohne Haken
        foreach (var bad in new[] { "http://8.8.8.8", "http://169.254.169.254", "http://[fe80::1]", "http://ai.example.com", "http://user@10.0.0.5", "http://10.0.0.5/path" })
            Assert.Equal(HttpStatusCode.BadRequest, (await Start(rig, "https://ai.example.com", inner: bad, priv: true)).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await Start(rig, "http://10.0.0.5:8080", priv: true)).StatusCode);                                               // die oeffentliche Adresse: nie http
    }

    [Fact]
    public async Task The_way_back_checks_session_state_and_iss_and_keeps_the_key_only_sealed()
    {
        var (rig, ai) = await StartAsync(); await using var _r = rig;
        // ohne Sitzung kommt nur die Anmeldung, nie ein Austausch
        var anon = await rig.Http.GetAsync("/settings/ai/link-return?code=x&state=y&iss=" + Uri.EscapeDataString(AiAddress) + "&jb=1", TestContext.Current.CancellationToken);
        Assert.DoesNotContain("verbunden", (await Body(anon)).Replace("nicht", ""));
        Assert.DoesNotContain("POST /api/connect/token", ai.Calls);

        // ein falscher state, ein falscher iss: nichts wird getauscht
        Assert.Equal(HttpStatusCode.BadRequest, (await LinkAiAsync(rig, ai, stateOverride: "made-up-state-0123456789012345")).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await LinkAiAsync(rig, ai, iss: "http://evil.localhost:1")).StatusCode);
        Assert.DoesNotContain("POST /api/connect/token", ai.Calls);
        Assert.Null(await rig.Db.ScalarAsync<string?>("select value from instance_settings where key = 'ai.link'"));

        // eine andere Sitzung kann den Vorgang nicht abschliessen (der Vorgang ist an die Sitzung gebunden)
        var (other, _) = await rig.SecondPersonAsync();
        Assert.Equal(HttpStatusCode.Forbidden, (await LinkAiAsync(rig, ai, cookie: other)).StatusCode);                 // kein Eigentuemer
        Assert.DoesNotContain("POST /api/connect/token", ai.Calls);

        // der richtige Weg: einmal; der Schluessel liegt verschluesselt, nie im Klartext in der Datenbank
        var ok = await LinkAiAsync(rig, ai);
        Assert.Equal(HttpStatusCode.OK, ok.StatusCode);
        Assert.Contains("POST /api/connect/token", ai.Calls);
        var stored = await rig.Db.ScalarAsync<string>("select value from instance_settings where key = 'ai.link'");
        Assert.DoesNotContain(ManageKey, stored!); Assert.Contains("sealedKey", stored!);
        Assert.DoesNotContain(ManageKey, await DumpAsync(rig));
        var state = await Json(await rig.Http.SendAsync(Req(HttpMethod.Get, "/api/ai/link", rig.Cookie), TestContext.Current.CancellationToken));
        Assert.True(state.GetProperty("linked").GetBoolean()); Assert.Equal(AiAddress, state.GetProperty("base").GetString());
        Assert.DoesNotContain("key", state.ToString().ToLowerInvariant().Replace("sealedkey", ""));                      // der Stand nennt nie einen Schluessel
        Assert.Contains("ai.link", await DumpAsync(rig));

        // derselbe Rueckweg ein zweites Mal findet keinen Vorgang mehr
        var again = new HttpRequestMessage(HttpMethod.Get, "/settings/ai/link-return?code=" + ai.ExpectedCode + "&state=x&iss=" + Uri.EscapeDataString(AiAddress) + "&jb=1"); again.Headers.Add("Cookie", rig.Cookie);
        Assert.Equal(HttpStatusCode.BadRequest, (await rig.Http.SendAsync(again, TestContext.Current.CancellationToken)).StatusCode);
    }

    private static async Task<string> DumpAsync(OidcRig rig)
    {
        var sb = new StringBuilder();
        foreach (var t in new[] { "instance_settings", "security_audit", "app_links", "ai_apps" })
            try { sb.AppendLine(await rig.Db.ScalarAsync<string>($"select coalesce(string_agg(row_to_json(x)::text, E'\\n'), '') from {t} x") ?? ""); } catch { }
        return sb.ToString();
    }

    // ---------------------------------------------------------------- eine App bei JulOS mit KI verbinden

    [Fact]
    public async Task Connecting_an_app_with_ai_creates_its_entry_in_the_ai_app_and_returns_ai_base_and_key_and_the_julos_key_has_no_ai()
    {
        var (rig, ai) = await StartAsync(); await using var _r = rig;
        Assert.Equal(HttpStatusCode.OK, (await LinkAiAsync(rig, ai)).StatusCode);
        var ask = NewAsk(signIn: false);
        var (res, body) = await ConfirmAsync(rig, ask, new { ai = true });
        Assert.Equal(HttpStatusCode.OK, res.StatusCode);
        var q = Location(body);
        var ex = await Exchange(rig, q["code"], ask.Verifier, Return);
        var j = await Json(ex);
        Assert.Equal(AiAddress, j.GetProperty("ai").GetProperty("base").GetString());
        var remoteKey = j.GetProperty("ai").GetProperty("key").GetString()!;
        Assert.Single(ai.Entries); Assert.Equal(remoteKey, ai.Entries.Values.Single().Key);
        Assert.Equal("Calendar", ai.Entries.Values.Single().Name);
        using (var sent = JsonDocument.Parse(ai.Bodies.Single())) Assert.Equal(["ai"], sent.RootElement.GetProperty("scopes").EnumerateArray().Select(e => e.GetString()).ToArray());
        // der Schluessel bei JulOS traegt kein ai (er dient dem Entkoppeln); der Schluessel der KI-App steht nirgends in der Datenbank
        Assert.Equal(0L, await rig.Db.ScalarAsync<long>("select count(*) from ai_apps where 'ai' = any(scopes)"));
        var julosKey = j.GetProperty("key").GetString()!;
        Assert.NotEmpty(julosKey);                                                              // den Schluessel gibt es, er traegt kein ai (die KI-API von JulOS gibt es nicht mehr)
        Assert.DoesNotContain(remoteKey, await DumpAsync(rig));
        Assert.DoesNotContain(ManageKey, await DumpAsync(rig).ContinueWith(t => t.Result.Replace("sealedKey", "")));
        Assert.Contains("ki=ki-app", await DumpAsync(rig));
    }

    [Fact]
    public async Task When_the_ai_app_fails_the_whole_connect_fails_with_a_clear_message_and_nothing_is_left()
    {
        var (rig, ai) = await StartAsync(); await using var _r = rig;
        Assert.Equal(HttpStatusCode.OK, (await LinkAiAsync(rig, ai)).StatusCode);
        ai.Fail = true;
        var (res, body) = await ConfirmAsync(rig, NewAsk(signIn: false), new { ai = true });
        Assert.Equal(HttpStatusCode.BadGateway, res.StatusCode);
        Assert.Contains("Es wurde nichts verbunden", body.GetProperty("error").GetString());
        Assert.Equal(0L, await rig.Db.ScalarAsync<long>("select count(*) from app_links"));
        Assert.Equal(0L, await rig.Db.ScalarAsync<long>("select count(*) from ai_apps"));
        Assert.Empty(ai.Entries);

        // schlaegt ein spaeterer Schritt fehl (die KI-App war schon erreicht), wird der Eintrag dort wieder entfernt: Wir setzen den Name dort als vergeben (409 auf alle Namen)
        ai.Fail = false;
        foreach (var n in new[] { "Calendar", "Calendar (app.example)" }.Concat(Enumerable.Range(2, 18).Select(i => "Calendar " + i))) ai.Entries[Guid.NewGuid()] = (n, "k");
        var (res2, body2) = await ConfirmAsync(rig, NewAsk(signIn: false), new { ai = true });
        Assert.Equal(HttpStatusCode.BadGateway, res2.StatusCode);
        Assert.Equal(0L, await rig.Db.ScalarAsync<long>("select count(*) from app_links"));
    }

    [Fact]
    public async Task Reconnecting_replaces_the_remote_entry_and_unlinking_at_julos_removes_it()
    {
        var (rig, ai) = await StartAsync(); await using var _r = rig;
        Assert.Equal(HttpStatusCode.OK, (await LinkAiAsync(rig, ai)).StatusCode);
        var first = NewAsk(signIn: false);
        var (_, b1) = await ConfirmAsync(rig, first, new { ai = true });
        var j1 = await Json(await Exchange(rig, Location(b1)["code"], first.Verifier, Return));
        var old = ai.Entries.Keys.Single();

        var second = NewAsk(signIn: false, tweak: q => q["newKey"] = "1");      // ohne newKey bliebe der Eintrag (siehe unten)
        var (r2, b2) = await ConfirmAsync(rig, second, new { ai = true });
        Assert.Equal(HttpStatusCode.OK, r2.StatusCode);
        var j2 = await Json(await Exchange(rig, Location(b2)["code"], second.Verifier, Return));
        Assert.Single(ai.Entries);                                                       // der alte ist weg, ein neuer da
        Assert.DoesNotContain(old, ai.Entries.Keys);
        Assert.Equal("Calendar", ai.Entries.Values.Single().Name);                       // der Hilfsname ist wieder der richtige
        Assert.NotEqual(j1.GetProperty("ai").GetProperty("key").GetString(), j2.GetProperty("ai").GetProperty("key").GetString());
        Assert.Equal(ai.Entries.Values.Single().Key, j2.GetProperty("ai").GetProperty("key").GetString());

        // die App entkoppelt sich mit ihrem Schluessel: der Eintrag in der KI-App wird entfernt
        var unlink = await rig.Http.SendAsync(new HttpRequestMessage(HttpMethod.Delete, "/api/connect/me") { Headers = { { "Authorization", "Bearer " + j2.GetProperty("key").GetString() } } }, TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.NoContent, unlink.StatusCode);
        Assert.Empty(ai.Entries);
    }

    [Fact]
    public async Task Reconnecting_without_newKey_keeps_the_entry_in_the_ai_app_and_the_answer_says_keyKept_without_a_key()
    {
        var (rig, ai) = await StartAsync(); await using var _r = rig;
        Assert.Equal(HttpStatusCode.OK, (await LinkAiAsync(rig, ai)).StatusCode);
        var first = NewAsk(signIn: false);
        var (_, b1) = await ConfirmAsync(rig, first, new { ai = true });
        var j1 = await Json(await Exchange(rig, Location(b1)["code"], first.Verifier, Return));
        var entry = ai.Entries.Single();

        var second = NewAsk(signIn: false);
        var (_, b2) = await ConfirmAsync(rig, second, new { ai = true });
        var j2 = await Json(await Exchange(rig, Location(b2)["code"], second.Verifier, Return, "1", j1.GetProperty("key").GetString()));
        Assert.Equal(entry, ai.Entries.Single());                                          // derselbe Eintrag mit demselben Schluessel
        Assert.Equal(entry.Value.Key, j1.GetProperty("ai").GetProperty("key").GetString());
        Assert.False(j2.TryGetProperty("key", out _));
        Assert.True(j2.GetProperty("keyKept").GetBoolean());
        Assert.Equal(AiAddress, j2.GetProperty("ai").GetProperty("base").GetString());
        Assert.False(j2.GetProperty("ai").TryGetProperty("key", out _));
        Assert.True(j2.GetProperty("ai").GetProperty("keyKept").GetBoolean());
    }

    [Fact]
    public async Task A_failed_renewal_leaves_the_code_invalid_not_reused_so_a_retry_revokes_nothing_and_the_old_key_still_works()
    {
        var (rig, ai) = await StartAsync(); await using var _r = rig;
        Assert.Equal(HttpStatusCode.OK, (await LinkAiAsync(rig, ai)).StatusCode);
        var first = NewAsk(signIn: false);
        var (_, b1) = await ConfirmAsync(rig, first, new { ai = true });
        var j1 = await Json(await Exchange(rig, Location(b1)["code"], first.Verifier, Return));
        var hubKey = j1.GetProperty("key").GetString()!;

        var second = NewAsk(signIn: false);
        var (_, b2) = await ConfirmAsync(rig, second, new { ai = true });
        var code = Location(b2)["code"];
        ai.Fail = true;                                                                    // no marker: the exchange renews the entry, the AI app is down
        Assert.Equal(HttpStatusCode.BadGateway, (await Exchange(rig, code, second.Verifier, Return)).StatusCode);
        ai.Fail = false;
        var retry = await Exchange(rig, code, second.Verifier, Return);                    // the same code again: invalid, never "reused" (that would revoke the link)
        Assert.Equal(HttpStatusCode.BadRequest, retry.StatusCode);
        Assert.Equal(HttpStatusCode.OK, await Probe(rig, hubKey));
        Assert.Single(ai.Entries);
        Assert.NotNull(await rig.Db.ScalarAsync<Guid?>("select ai_remote_id from app_links"));
    }

    [Fact]
    public async Task A_renewed_entry_keeps_the_old_caps_when_the_consent_did_not_tick_ai_and_the_done_audit_names_the_outcome()
    {
        var (rig, ai) = await StartAsync(); await using var _r = rig;
        Assert.Equal(HttpStatusCode.OK, (await LinkAiAsync(rig, ai)).StatusCode);
        var first = NewAsk(signIn: false);
        var (_, b1) = await ConfirmAsync(rig, first, new { ai = true, daily = 1000, monthly = 5000 });
        await Exchange(rig, Location(b1)["code"], first.Verifier, Return);
        ai.Bodies.Clear();

        var second = NewAsk(signIn: false);
        var (_, b2) = await ConfirmAsync(rig, second, new { ai = false });                 // no AI tick: the caps are not in the consent
        Assert.Equal(HttpStatusCode.OK, (await Exchange(rig, Location(b2)["code"], second.Verifier, Return)).StatusCode);   // no marker: renewed
        Assert.Equal(2, ai.Bodies.Count);                                                  // the new entry (POST) and its rename (PUT)
        foreach (var b in ai.Bodies)
        {
            using var d = JsonDocument.Parse(b);
            Assert.Equal(1000, d.RootElement.GetProperty("dailyTokens").GetInt64());
            Assert.Equal(5000, d.RootElement.GetProperty("monthlyTokens").GetInt64());
        }
        Assert.Equal(1000L, await rig.Db.ScalarAsync<long>("select remote_daily from app_links"));
        // the consent says nothing about the key; the done audit names the real outcome
        Assert.Equal(0L, await rig.Db.ScalarAsync<long>("select count(*) from security_audit where detail like '%schluessel=behalten%' and event = 'app.reconnect'"));
        Assert.Equal(1L, await rig.Db.ScalarAsync<long>("select count(*) from security_audit where event = 'app.connect.done' and detail like '%schluessel=neu%' and id = (select max(id) from security_audit where event = 'app.connect.done')"));
    }

    [Fact]
    public async Task Without_proof_or_marker_the_ai_entry_is_renewed_and_ai_key_is_sent_and_a_first_ai_tick_on_a_kept_key_sends_ai_key()
    {
        var (rig, ai) = await StartAsync(); await using var _r = rig;
        Assert.Equal(HttpStatusCode.OK, (await LinkAiAsync(rig, ai)).StatusCode);
        var first = NewAsk(signIn: false);
        var (_, b1) = await ConfirmAsync(rig, first, new { ai = true });
        var j1 = await Json(await Exchange(rig, Location(b1)["code"], first.Verifier, Return));
        var hubKey = j1.GetProperty("key").GetString()!;
        var entry = ai.Entries.Single();

        // Marker, aber ohne Beweis: beide Schluessel neu (auch ai.key), nie ai.keyKept bei einem frischen Hauptschluessel
        var second = NewAsk(signIn: false);
        var (_, b2) = await ConfirmAsync(rig, second, new { ai = true });
        var j2 = await Json(await Exchange(rig, Location(b2)["code"], second.Verifier, Return, "1", null));
        Assert.NotEqual(hubKey, j2.GetProperty("key").GetString());
        Assert.False(j2.TryGetProperty("keyKept", out _));
        Assert.False(j2.GetProperty("ai").TryGetProperty("keyKept", out _));
        Assert.Equal(ai.Entries.Values.Single().Key, j2.GetProperty("ai").GetProperty("key").GetString());
        Assert.NotEqual(entry.Value.Key, j2.GetProperty("ai").GetProperty("key").GetString());
        Assert.Equal("Calendar", ai.Entries.Values.Single().Name);
    }

    [Fact]
    public async Task A_kept_hub_key_without_an_ai_key_from_the_hub_gets_ai_key_when_ai_is_ticked_later()
    {
        var (rig, ai) = await StartAsync(); await using var _r = rig;
        Assert.Equal(HttpStatusCode.OK, (await LinkAiAsync(rig, ai)).StatusCode);
        var first = NewAsk(signIn: false);
        var (_, b1) = await ConfirmAsync(rig, first, new { ai = false });
        var j1 = await Json(await Exchange(rig, Location(b1)["code"], first.Verifier, Return));
        Assert.Empty(ai.Entries);
        var second = NewAsk(signIn: false);
        var (_, b2) = await ConfirmAsync(rig, second, new { ai = true });
        var j2 = await Json(await Exchange(rig, Location(b2)["code"], second.Verifier, Return, "1", j1.GetProperty("key").GetString()));
        Assert.True(j2.GetProperty("keyKept").GetBoolean());
        Assert.False(j2.TryGetProperty("key", out _));
        Assert.Equal(ai.Entries.Values.Single().Key, j2.GetProperty("ai").GetProperty("key").GetString());       // der Schluessel dort ist neu, also wird er gesendet
        Assert.False(j2.GetProperty("ai").TryGetProperty("keyKept", out _));
    }

    // ---------------------------------------------------------------- reconnecting never loses the AI entry (audit finding 12)

    private const string AppOrigin = "https://todo.example";

    private static async Task<string> DockerKeyAsync(OidcRig rig)
    {
        var apps = rig.Server.Services.GetRequiredService<JulOS.Backend.Data.AiAppStore>();
        var (made, key) = await apps.CreateAsync("Docker app", [], TestContext.Current.CancellationToken);
        await apps.SetScopesAsync(made!.Id, ["apps.install"], TestContext.Current.CancellationToken);
        return key!;
    }

    /// <summary>One install through the Docker app's key (issue a code, exchange it); returns the answer of the exchange.</summary>
    private static async Task<JsonElement> InstallAsync(OidcRig rig, string dockerKey, string want, bool replace = false)
    {
        var body = new Dictionary<string, object?> { ["name"] = "Todo", ["origin"] = AppOrigin, ["want"] = want, ["signin_redirect"] = AppOrigin + "/cb", ["signin_post_logout"] = AppOrigin + "/bye", ["signin_roles"] = "member,viewer" };
        if (replace) body["replace"] = true;
        var issue = new HttpRequestMessage(HttpMethod.Post, "/api/apps/install-code") { Content = JsonContent.Create(body) };
        issue.Headers.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", dockerKey);
        var res = await rig.Http.SendAsync(issue, TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.OK, res.StatusCode);
        var code = (await Json(res)).GetProperty("code").GetString()!;
        var ex = await rig.Http.SendAsync(new HttpRequestMessage(HttpMethod.Post, "/api/connect/token") { Content = JsonContent.Create(new Dictionary<string, string?> { ["grant"] = "install", ["code"] = code, ["origin"] = AppOrigin }) }, TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.OK, ex.StatusCode);
        return await Json(ex);
    }

    private static async Task AssertOneWorkingEntryAsync(OidcRig rig, FakeAi ai)
    {
        var entry = Assert.Single(ai.Entries);
        Assert.Equal(entry.Key, await rig.Db.ScalarAsync<Guid?>("select ai_remote_id from app_links"));
    }

    [Fact]
    public async Task A_reinstall_that_does_not_ask_for_ai_renews_the_entry_in_the_ai_app()
    {
        var (rig, ai) = await StartAsync(); await using var _r = rig;
        Assert.Equal(HttpStatusCode.OK, (await LinkAiAsync(rig, ai)).StatusCode);
        var docker = await DockerKeyAsync(rig);
        var j1 = await InstallAsync(rig, docker, "ai,tools");
        var first = ai.Entries.Single();
        var j2 = await InstallAsync(rig, docker, "tools", replace: true);
        await AssertOneWorkingEntryAsync(rig, ai);
        Assert.NotEqual(first.Value.Key, ai.Entries.Values.Single().Key);                      // renewed, not kept: the key is new
        Assert.Equal(ai.Entries.Values.Single().Key, j2.GetProperty("ai").GetProperty("key").GetString());
    }

    [Fact]
    public async Task A_reconnect_without_the_ai_tick_and_with_the_proof_of_the_kept_key_keeps_the_entry()
    {
        var (rig, ai) = await StartAsync(); await using var _r = rig;
        Assert.Equal(HttpStatusCode.OK, (await LinkAiAsync(rig, ai)).StatusCode);
        var first = NewAsk(signIn: false);
        var (_, b1) = await ConfirmAsync(rig, first, new { ai = true });
        var j1 = await Json(await Exchange(rig, Location(b1)["code"], first.Verifier, Return));
        var entry = ai.Entries.Single();
        var second = NewAsk(signIn: false);
        var (_, b2) = await ConfirmAsync(rig, second, new { ai = false });
        var j2 = await Json(await Exchange(rig, Location(b2)["code"], second.Verifier, Return, "1", j1.GetProperty("key").GetString()));
        Assert.Equal(entry, ai.Entries.Single());
        await AssertOneWorkingEntryAsync(rig, ai);
        Assert.True(j2.GetProperty("ai").GetProperty("keyKept").GetBoolean());
    }

    [Fact]
    public async Task A_reconnect_without_the_ai_tick_after_the_key_was_set_inactive_renews_the_entry_instead_of_dropping_it()
    {
        var (rig, ai) = await StartAsync(); await using var _r = rig;
        Assert.Equal(HttpStatusCode.OK, (await LinkAiAsync(rig, ai)).StatusCode);
        var first = NewAsk(signIn: false);
        var (_, b1) = await ConfirmAsync(rig, first, new { ai = true, daily = 1000, monthly = 5000 });
        await Exchange(rig, Location(b1)["code"], first.Verifier, Return);
        var apps = rig.Server.Services.GetRequiredService<JulOS.Backend.Data.AiAppStore>();
        var julosApp = await rig.Db.ScalarAsync<Guid>("select ai_app_id from app_links");
        await apps.SetActiveAsync(julosApp, false, TestContext.Current.CancellationToken);         // blocked, the link is not revoked

        var second = NewAsk(signIn: false);
        var (_, b2) = await ConfirmAsync(rig, second, new { ai = false });
        var j2 = await Json(await Exchange(rig, Location(b2)["code"], second.Verifier, Return));
        await AssertOneWorkingEntryAsync(rig, ai);
        Assert.Equal(ai.Entries.Values.Single().Key, j2.GetProperty("ai").GetProperty("key").GetString());
        Assert.Equal(1000L, await rig.Db.ScalarAsync<long>("select remote_daily from app_links"));      // the old caps stay
    }

    [Fact]
    public async Task Renewing_the_entry_during_the_exchange_keeps_the_installer_the_generation_and_the_dates_of_the_link()
    {
        var (rig, _) = await StartAsync(); await using var _r = rig;
        var links = rig.Server.Services.GetRequiredService<JulOS.Backend.Data.AppLinkStore>();
        var ct = TestContext.Current.CancellationToken;
        var docker = await DockerKeyAsync(rig);
        var dockerId = (await rig.Server.Services.GetRequiredService<JulOS.Backend.Data.AiAppStore>().FindByKeyAsync(docker, ct))!.Id;
        var link = await links.SaveAsync(AppOrigin, "Todo", null, null, AppOrigin + "/cb", null, ct);
        await links.SetInstalledByAsync(link.Id, dockerId, ct);
        var remote = Guid.NewGuid();
        await links.SetRemoteAsync(link.Id, remote, 10, 20, ct);
        var after = (await links.FindAsync(link.Id, ct))!;
        Assert.Equal(dockerId, await links.InstalledByAsync(link.Id, ct));
        Assert.Equal(link.Generation, after.Generation);
        Assert.Equal(link.LinkedAt, after.LinkedAt);
        Assert.Equal(link.ReturnUri, after.ReturnUri);
        Assert.Equal((remote, 10L, 20L), (after.AiRemoteId!.Value, after.RemoteDaily!.Value, after.RemoteMonthly!.Value));
    }

    [Fact]
    public async Task Without_an_ai_link_the_ai_tick_is_refused_and_unlinking_julos_from_the_ai_app_forgets_the_key()
    {
        var (rig, ai) = await StartAsync(); await using var _r = rig;
        var ask = NewAsk(signIn: false);
        // seit A6 gibt es KI nur ueber die KI-App: ohne Verbindung zu ihr ist der Haken "KI" abgelehnt (409), nichts wird angelegt
        var (refused, _) = await ConfirmAsync(rig, ask, new { ai = true });
        Assert.Equal(HttpStatusCode.Conflict, refused.StatusCode);
        Assert.Equal(0L, await rig.Db.ScalarAsync<long>("select count(*) from ai_apps"));
        // ohne den Haken geht das Verbinden wie sonst, der Schluessel traegt kein ai
        var ask2 = NewAsk(signIn: false, name: "Calendar 2");
        var (res, body) = await ConfirmAsync(rig, ask2);
        Assert.Equal(HttpStatusCode.OK, res.StatusCode);
        var j = await Json(await Exchange(rig, Location(body)["code"], ask2.Verifier, Return));
        Assert.Equal(JsonValueKind.Null, j.GetProperty("ai").ValueKind);                       // die KI gibt es nur ueber die KI-App
        Assert.Equal(0L, await rig.Db.ScalarAsync<long>("select count(*) from ai_apps where 'ai' = any(scopes)"));
        Assert.Empty(ai.Calls);

        // verbunden und wieder getrennt: DELETE /api/connect/me der KI-App, der Schluessel ist vergessen
        Assert.Equal(HttpStatusCode.OK, (await LinkAiAsync(rig, ai)).StatusCode);
        await Fresh(rig, true);
        var cut = await rig.Http.SendAsync(Req(HttpMethod.Delete, "/api/ai/link", rig.Cookie), TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.NoContent, cut.StatusCode);
        Assert.True(ai.Unlinked);
        Assert.Null(await rig.Db.ScalarAsync<string?>("select value from instance_settings where key = 'ai.link'"));
    }

    [Fact]
    public void The_client_for_an_inner_http_address_reaches_only_loopback_and_the_local_network()
    {
        foreach (var ok in new[] { "127.0.0.1", "10.1.2.3", "172.16.0.9", "172.31.255.1", "192.168.0.1", "100.64.0.1", "::1", "fd12::1" })
            Assert.True(JulOS.Backend.Services.OidcHttp.InnerAllowed(IPAddress.Parse(ok)), ok);
        foreach (var no in new[] { "8.8.8.8", "93.184.216.34", "169.254.169.254", "169.254.1.1", "0.0.0.0", "255.255.255.255", "224.0.0.1", "fe80::1", "fd00:ec2::254", "2001:4860:4860::8888", "192.0.0.192" })
            Assert.False(JulOS.Backend.Services.OidcHttp.InnerAllowed(IPAddress.Parse(no)), no);
        Assert.True(JulOS.Backend.Services.OidcHttp.InnerAllowed(IPAddress.Parse("::ffff:10.0.0.1")));                 // IPv4 in IPv6 gilt wie IPv4
        Assert.False(JulOS.Backend.Services.OidcHttp.InnerAllowed(IPAddress.Parse("::ffff:169.254.169.254")));
    }

    [Fact]
    public async Task An_entry_that_cannot_be_removed_in_the_ai_app_is_kept_as_pending_and_removed_later_at_the_next_call_or_by_the_worker()
    {
        var (rig, ai) = await StartAsync(); await using var _r = rig;
        var link = rig.Server.Services.GetRequiredService<AiLinkService>();
        Assert.Equal(HttpStatusCode.OK, (await LinkAiAsync(rig, ai)).StatusCode);
        var a1 = NewAsk(signIn: false); var (_, b1) = await ConfirmAsync(rig, a1, new { ai = true });
        var j1 = await Json(await Exchange(rig, Location(b1)["code"], a1.Verifier, Return));
        var entry = ai.Entries.Keys.Single();

        // die KI-App antwortet nicht: das Entkoppeln bei JulOS geht trotzdem durch, der Eintrag dort wird vorgemerkt
        ai.Fail = true;
        var unlink = await rig.Http.SendAsync(new HttpRequestMessage(HttpMethod.Delete, "/api/connect/me") { Headers = { { "Authorization", "Bearer " + j1.GetProperty("key").GetString() } } }, TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.NoContent, unlink.StatusCode);
        Assert.Contains(entry, ai.Entries.Keys);
        Assert.Equal([entry], link.Pending());
        Assert.Equal(0L, await rig.Db.ScalarAsync<long>("select count(*) from app_links where ai_remote_id is not null"));
        Assert.Contains("vorgemerkt", await DumpAsync(rig));
        var state = await Json(await rig.Http.SendAsync(Req(HttpMethod.Get, "/api/ai/link", rig.Cookie), TestContext.Current.CancellationToken));
        Assert.Equal(1, state.GetProperty("pending").GetInt32());                                                      // die Karte zeigt die Zahl

        // solange die KI-App nicht antwortet, bleibt es stehen
        Assert.Equal(1, await link.RetryPendingAsync());
        Assert.Contains(entry, ai.Entries.Keys);
        // sie ist wieder da: der Wiederholungsversuch (der des Arbeiters) entfernt den Eintrag
        ai.Fail = false;
        Assert.Equal(0, await link.RetryPendingAsync());
        Assert.Empty(ai.Entries); Assert.Empty(link.Pending());

        // der naechste Aufruf bei der KI-App versucht es von selbst: ein neuer Eintrag stoesst die alten an
        await link.AddPendingAsync(Guid.NewGuid());
        var ghost = Guid.NewGuid(); ai.Entries[ghost] = ("Ghost", "k"); await link.AddPendingAsync(ghost);
        var a2 = NewAsk(signIn: false); await ConfirmAsync(rig, a2, new { ai = true });
        Assert.DoesNotContain(ghost, ai.Entries.Keys); Assert.Empty(link.Pending());                                   // ein Eintrag, den es dort nicht (mehr) gibt (404), zaehlt als entfernt
    }
}

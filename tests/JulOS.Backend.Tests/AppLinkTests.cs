using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using JulOS.Backend.Logic;
using Microsoft.Extensions.DependencyInjection;
using static JulOS.Backend.Tests.ApiKit;

namespace JulOS.Backend.Tests;

/// <summary>
/// Eine App durch einmaliges Anmelden verbinden (docs/SCOPE-HUB.md Teil e), durch die echte Middleware und die Datenbank: Eingaben (ein Ursprung, https, state, S256), Sitzung und frische Freigabe fuer die Seite,
/// der Code (Hash, 60 Sekunden, einmal, Verifier, Rueckkehr-Adresse), Widerruf bei Wiederverwendung, Sperre fuer falsche Vorlagen, Entkoppeln mit dem Schluessel der App, Verlauf ohne Schluessel.
/// </summary>
public sealed class AppLinkTests
{
    internal const string Origin = "https://app.example";
    internal const string Return = "https://app.example/linked";

    internal static string State => "state-" + Guid.NewGuid().ToString("N");            // 38 Zeichen

    /// <summary>Eine Anfrage der App: Verifier, Herausforderung und die Adresse der Seite.</summary>
    internal sealed record Ask(string Verifier, string State, string Url)
    {
        public string Challenge => OidcRules.S256(Verifier);
    }

    internal static Ask NewAsk(bool signIn = true, string name = "Calendar", Action<Dictionary<string, string?>>? tweak = null)
    {
        var verifier = OidcRig.NewVerifier();
        var state = State;
        var q = new Dictionary<string, string?> { ["app"] = name, ["return"] = Return, ["want"] = signIn ? "tools,signin" : "tools", ["state"] = state, ["code_challenge"] = OidcRules.S256(verifier), ["code_challenge_method"] = "S256" };
        if (signIn)
        {
            q["signin_redirect"] = "https://app.example/cb"; q["signin_post_logout"] = "https://app.example/bye"; q["signin_backchannel_logout"] = "https://app.example/logout"; q["signin_roles"] = "member,viewer";
        }
        tweak?.Invoke(q);
        return new Ask(verifier, state, "/connect?" + string.Join("&", q.Where(p => p.Value is not null).Select(p => Uri.EscapeDataString(p.Key) + "=" + Uri.EscapeDataString(p.Value!))));
    }

    internal static HttpRequestMessage Page(string url, string? cookie, bool bounced = true)
    {
        var req = new HttpRequestMessage(HttpMethod.Get, bounced ? url + "&jb=1" : url);
        if (cookie is not null) req.Headers.Add("Cookie", cookie);
        return req;
    }

    internal static async Task<string> Html(HttpResponseMessage r) => await r.Content.ReadAsStringAsync(TestContext.Current.CancellationToken);

    internal static string FormToken(string html) => Regex.Match(html, "name=\"form_token\" value=\"([^\"]+)\"").Groups[1].Value;

    /// <summary>Die Freigabe mit dem zweiten Faktor direkt setzen (oder nehmen): der Weg dorthin ist in den Tests der Anmeldung geprueft.</summary>
    internal static Task Fresh(OidcRig rig, bool on) =>
        rig.Db.ExecAsync(on ? "update sessions set step_up_until = now() + interval '30 minutes', step_up_once = false" : "update sessions set step_up_until = null, step_up_once = false");

    internal static async Task<OidcRig> Start(TimeProvider? time = null)
    {
        var rig = await OidcRig.CreateAsync(time: time);
        await Fresh(rig, true);
        return rig;
    }

    /// <summary>Seite laden und Verbinden (oder Abbrechen) wie das Skript der Seite: gibt die Adresse, zu der der Browser geht.</summary>
    internal static async Task<(HttpResponseMessage Response, JsonElement Body)> ConfirmAsync(OidcRig rig, Ask ask, object? choice = null, string action = "link", string? cookie = null, string? token = null)
    {
        await Fresh(rig, true);                                                       // das Verbinden verbraucht die Freigabe jedes Mal
        var page = await rig.Http.SendAsync(Page(ask.Url, cookie ?? rig.Cookie), TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.OK, page.StatusCode);
        var html = await Html(page);
        var q = System.Web.HttpUtility.ParseQueryString(ask.Url[(ask.Url.IndexOf('?') + 1)..]);
        var body = new Dictionary<string, object?>
        {
            ["action"] = action, ["form_token"] = token ?? FormToken(html), ["app"] = q["app"], ["want"] = q["want"], ["code_challenge_method"] = "S256", ["return"] = q["return"], ["state"] = q["state"], ["code_challenge"] = q["code_challenge"],
            ["signin_redirect"] = q["signin_redirect"], ["signin_post_logout"] = q["signin_post_logout"], ["signin_backchannel_logout"] = q["signin_backchannel_logout"], ["signin_roles"] = q["signin_roles"],
            ["newKey"] = q["newKey"] == "1", ["ai"] = false, ["tools"] = true, ["signIn"] = q["signin_redirect"] is not null, ["daily"] = 1000, ["monthly"] = 5000,       // seit A6 gibt es KI nur ueber die KI-App (AiLinkTests); die Vorgabe dieser Tests ist ein Schluessel mit tools und signin
        };
        if (choice is not null) foreach (var p in choice.GetType().GetProperties()) body[p.Name] = p.GetValue(choice);
        var res = await rig.Http.SendAsync(Req(HttpMethod.Post, "/connect", cookie ?? rig.Cookie, body), TestContext.Current.CancellationToken);
        return (res, res.Content.Headers.ContentType?.MediaType == "application/json" ? await Json(res) : default);
    }

    /// <summary>
    /// Ob ein Schluessel gilt, ohne etwas zu tun: ein tools/list am Werkzeug-Tor (200: gueltig, aktiv und mit dem Recht tools; 401: kein Schluessel; 403: gesperrt oder ohne das Recht). Das Tor ist dafuer eingeschaltet.
    /// Seit A6 gibt es die KI-API von JulOS nicht mehr, an der diese Tests frueher den Schluessel pruefen konnten.
    /// </summary>
    internal static async Task<HttpStatusCode> Probe(OidcRig rig, string key)
    {
        await rig.Server.Services.GetRequiredService<JulOS.Backend.Data.McpSettings>().SetEnabledAsync(true, TestContext.Current.CancellationToken);
        await AiLinkKit.PointAiLinkAtKeyAsync(rig.Server.Services, key, TestContext.Current.CancellationToken);          // the door lets in only the AI app's key: this app plays it for the probe
        var req = Bearer(HttpMethod.Post, "/api/tools/v1", key);
        req.Content = JsonContent.Create(new { jsonrpc = "2.0", id = 1, method = "tools/list" });
        req.Headers.Add("X-Tool-Client", "probe"); req.Headers.Add("X-Tool-Client-Name", "Probe");
        return (await rig.Http.SendAsync(req, TestContext.Current.CancellationToken)).StatusCode;
    }

    internal static Dictionary<string, string> Location(JsonElement body) => OidcRig.Query(new HttpResponseMessage { Headers = { Location = new Uri(body.GetProperty("location").GetString()!) } });

    /// <summary>keyKeep: der Marker des Austauschs (nur "1" ist erlaubt); bearer: der alte Schluessel der App als Beweis, dass sie ihn noch hat.</summary>
    internal static Task<HttpResponseMessage> Exchange(OidcRig rig, string? code, string? verifier, string? ret = Return, string? keyKeep = null, string? bearer = null)
    {
        var body = new Dictionary<string, string?> { ["code"] = code, ["code_verifier"] = verifier, ["return"] = ret };
        if (keyKeep is not null) body["keyKeep"] = keyKeep;
        var req = new HttpRequestMessage(HttpMethod.Post, "/api/connect/token") { Content = JsonContent.Create(body) };
        if (bearer is not null) req.Headers.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", bearer);
        return rig.Http.SendAsync(req, TestContext.Current.CancellationToken);
    }

    internal static async Task<(string Code, JsonElement Tokens)> LinkAsync(OidcRig rig, Ask ask, object? choice = null, string? keyKeep = null, string? bearer = null)
    {
        var (res, body) = await ConfirmAsync(rig, ask, choice);
        Assert.True(res.StatusCode == HttpStatusCode.OK, res.StatusCode + " " + body);
        var q = Location(body);
        Assert.Equal(ask.State, q["state"]); Assert.Equal("http://localhost", q["iss"]);          // der Gewaehrer nennt sich im Rueckweg (RFC 9207)
        var ex = await Exchange(rig, q["code"], ask.Verifier, System.Web.HttpUtility.ParseQueryString(ask.Url[(ask.Url.IndexOf('?') + 1)..])["return"], keyKeep, bearer);
        Assert.True(ex.StatusCode == HttpStatusCode.OK, ex.StatusCode + " " + await ex.Content.ReadAsStringAsync(TestContext.Current.CancellationToken));
        return (q["code"], await Json(ex));
    }

    // ---------------------------------------------------------------- Eingaben (rein)

    [Fact]
    public void The_request_of_the_app_is_checked_one_origin_https_no_fragment_state_challenge_roles()
    {
        string v = OidcRules.S256("verifier-" + new string('x', 40));
        (AppLinkRequest? R, string? E) Check(string? ret = Return, string? want = null, string? state = "state-0123456789012345678", string? challenge = null, string? method = null, string? redirect = null, string? post = null, string? back = null, string? roles = null) =>
            AppLinkRules.Check("Calendar", ret, want ?? (redirect is null ? "ai" : "ai,signin"), state, challenge ?? v, method ?? "S256", redirect, post, back, roles);

        Assert.NotNull(Check().R);
        Assert.True(AppLinkRules.Check("Calendar", Return, "ai", "state-0123456789012345678", v, "S256", null, null, null, null, "1").Request!.NewKey);
        foreach (var bad in new[] { "0", "true", "", "2" }) Assert.NotNull(AppLinkRules.Check("Calendar", Return, "ai", "state-0123456789012345678", v, "S256", null, null, null, null, bad).Error);
        Assert.Equal(Origin, Check().R!.Origin);
        Assert.Equal("https://app.example", AppLinkRules.OriginOf("https://APP.example:443/x"));            // klein geschrieben, Standardport weg
        Assert.NotNull(Check(ret: "http://127.0.0.1:5000/linked", want: "ai,signin", redirect: "http://127.0.0.1:5000/cb", roles: "member").R);       // http nur fuer 127.0.0.1 und localhost
        Assert.NotNull(Check(ret: "http://localhost:5000/linked").R);
        Assert.NotNull(Check(redirect: "https://app.example/cb", post: "https://app.example/bye", back: "https://app.example/out", roles: "member, viewer").R);

        // was nicht geht
        Assert.Null(Check(ret: "http://app.example/linked").R);                                           // http zu einem fremden Host
        Assert.Null(Check(ret: "https://app.example/linked#frag").R);                                     // Fragment
        Assert.Null(Check(ret: "javascript:alert(1)").R);
        Assert.Null(Check(ret: null).R);
        Assert.Null(Check(ret: "https://user:pw@app.example/linked").R);
        Assert.Null(Check(redirect: "https://other.example/cb", roles: "member").R);                      // anderer Ursprung
        Assert.Null(Check(redirect: "https://app.example:8443/cb", roles: "member").R);                   // anderer Port ist ein anderer Ursprung
        Assert.Null(Check(redirect: "http://app.example/cb", roles: "member").R);
        Assert.Null(Check(redirect: "https://app.example/cb", back: "https://evil.example/x", roles: "member").R);
        Assert.Null(Check(redirect: "https://app.example/cb", post: "https://app.example/bye#f", roles: "member").R);
        Assert.Null(Check(redirect: "https://app.example/cb").R);                                         // Rollen fehlen
        Assert.Null(Check(redirect: "https://app.example/cb", roles: "Member").R);                        // keine einfachen Namen
        Assert.Null(Check(redirect: "https://app.example/cb", roles: "a,a").R);
        Assert.NotNull(Check(post: "https://app.example/bye", roles: "x").R);                              // ohne signin in want zaehlen die signin_*-Angaben nicht
        Assert.Null(Check(want: "signin", roles: "member").R);                                             // signin ohne signin_redirect
        Assert.Null(Check(want: "nothing").R);                                                             // kein bekanntes Recht
        Assert.Null(Check(want: "").R);
        Assert.Equal(["ai", "notify"], Check(want: "ai, notify, unknown, ai").R!.Want);
        Assert.Null(AppLinkRules.Check("Calendar", Return, "ai", "state-0123456789012345678", v, null, null, null, null, null).Request);      // code_challenge_method fehlt: nur S256
        Assert.Equal("app.example", AppLinkRules.Check(null, Return, "ai", "state-0123456789012345678", v, "S256", null, null, null, null).Request!.Name);   // ohne Namen steht der Host da
        Assert.Null(Check(state: new string('a', 21)).R);                                                  // state 22 bis 128
        Assert.NotNull(Check(state: new string('a', 22)).R);
        Assert.NotNull(Check(state: new string('a', 128)).R);
        Assert.Null(Check(state: new string('a', 129)).R);
        Assert.Null(Check(state: new string('a', 21) + "&").R);
        Assert.Null(Check(challenge: "short").R);
        Assert.Null(Check(method: "plain").R);                                                             // nur S256
        Assert.NotNull(Check(method: "S256").R);

        var verifier = new string('v', 22);
        Assert.True(AppLinkRules.VerifierMatches(verifier, OidcRules.S256(verifier)));
        Assert.False(AppLinkRules.VerifierMatches(verifier + "x", OidcRules.S256(verifier)));
        Assert.False(AppLinkRules.VerifierMatches(new string('v', 21), OidcRules.S256(new string('v', 21))));          // zu kurz
        Assert.False(AppLinkRules.VerifierMatches(new string('v', 129), OidcRules.S256(new string('v', 129))));
        Assert.False(AppLinkRules.VerifierMatches(null, OidcRules.S256(verifier)));
    }

    [Fact]
    public async Task A_page_with_bad_input_is_refused_without_a_redirect_and_the_origin_check_covers_every_address()
    {
        await using var rig = await Start();
        foreach (var tweak in new Action<Dictionary<string, string?>>[]
        {
            q => q["signin_redirect"] = "https://other.example/cb",
            q => q["return"] = "http://app.example/linked",
            q => q["return"] = "https://app.example/linked#x",
            q => q["state"] = "short",
            q => q["code_challenge_method"] = "plain",
            q => q["signin_roles"] = "Bad Role",
        })
        {
            var res = await rig.Http.SendAsync(Page(NewAsk(tweak: tweak).Url, rig.Cookie), TestContext.Current.CancellationToken);
            Assert.Equal(HttpStatusCode.BadRequest, res.StatusCode);
            Assert.Null(res.Headers.Location);
            Assert.DoesNotContain("linkForm", await Html(res));
        }
    }

    [Fact]
    public async Task A_back_channel_address_that_is_never_allowed_makes_the_request_invalid()
    {
        await using var rig = await OidcRig.CreateAsync(publicUrl: "https://julos.example");           // kein Entwicklungs-Aussteller: Loopback bleibt verboten
        await Fresh(rig, true);
        foreach (var host in new[] { "127.0.0.1", "169.254.169.254", "localhost" })
        {
            var ask = NewAsk(tweak: q => { q["return"] = $"https://{host}/linked"; q["signin_redirect"] = $"https://{host}/cb"; q["signin_post_logout"] = null; q["signin_backchannel_logout"] = $"https://{host}/logout"; });
            var res = await rig.Http.SendAsync(Page(ask.Url, rig.Cookie), TestContext.Current.CancellationToken);
            Assert.Equal(HttpStatusCode.BadRequest, res.StatusCode);
            Assert.DoesNotContain("linkForm", await Html(res));
        }
    }

    // ---------------------------------------------------------------- Zugang zur Seite

    [Fact]
    public async Task No_session_reaches_the_page_and_a_session_without_the_second_factor_gets_only_the_question()
    {
        await using var rig = await Start();
        var ask = NewAsk();
        // ohne Sitzung: erst die Zwischenseite (das Cookie kommt von fremden Seiten nicht mit), dann die Anmeldung; nie das Formular, nie ein Zeichen fuer das Formular
        var bounce = await rig.Http.SendAsync(Page(ask.Url, null, bounced: false), TestContext.Current.CancellationToken);
        Assert.Contains("refresh", await Html(bounce));
        var login = await rig.Http.SendAsync(Page(ask.Url, null), TestContext.Current.CancellationToken);
        var loginHtml = await Html(login);
        Assert.Contains("oidcLogin", loginHtml);
        Assert.DoesNotContain("linkForm", loginHtml); Assert.DoesNotContain("form_token", loginHtml);
        // ein falsches Cookie ist keine Sitzung
        var forged = await rig.Http.SendAsync(Page(ask.Url, "julos_sid=" + new string('a', 43)), TestContext.Current.CancellationToken);
        Assert.DoesNotContain("linkForm", await Html(forged));

        // eine andere Person (nicht der Eigentuemer): 403
        var (anna, _) = await rig.SecondPersonAsync();
        var other = await rig.Http.SendAsync(Page(ask.Url, anna), TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.Forbidden, other.StatusCode);
        Assert.DoesNotContain("linkForm", await Html(other));

        // der Eigentuemer ohne frische Freigabe: nur die Frage nach dem Code; das Verbinden selbst gibt 403
        await Fresh(rig, false);
        var asking = await Html(await rig.Http.SendAsync(Page(ask.Url, rig.Cookie), TestContext.Current.CancellationToken));
        Assert.Contains("linkStepUp", asking); Assert.DoesNotContain("linkForm", asking); Assert.DoesNotContain("form_token", asking);
        await Fresh(rig, true);
        var token = FormToken(await Html(await rig.Http.SendAsync(Page(ask.Url, rig.Cookie), TestContext.Current.CancellationToken)));
        await Fresh(rig, false);
        var (res, body) = await ConfirmAsyncRaw(rig, ask, token);
        Assert.Equal(HttpStatusCode.Forbidden, res.StatusCode);
        Assert.Contains("Authenticator", body.GetProperty("error").GetString());
        Assert.Equal(0L, await rig.Db.ScalarAsync<long>("select count(*) from app_links"));
        Assert.Equal(0L, await rig.Db.ScalarAsync<long>("select count(*) from ai_apps"));

        // ohne Sitzung oder ohne Kopfzeile und Origin geht das Verbinden nicht (401, 403)
        var anon = await rig.Http.SendAsync(Req(HttpMethod.Post, "/connect", null, new { action = "link" }), TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.Unauthorized, anon.StatusCode);
        var req = Req(HttpMethod.Post, "/connect", rig.Cookie, new { action = "link" }); req.Headers.Remove("Origin"); req.Headers.Add("Origin", "https://evil.example");
        Assert.Equal(HttpStatusCode.Forbidden, (await rig.Http.SendAsync(req, TestContext.Current.CancellationToken)).StatusCode);
    }

    internal static async Task<(HttpResponseMessage, JsonElement)> ConfirmAsyncRaw(OidcRig rig, Ask ask, string token)
    {
        var q = System.Web.HttpUtility.ParseQueryString(ask.Url[(ask.Url.IndexOf('?') + 1)..]);
        var res = await rig.Http.SendAsync(Req(HttpMethod.Post, "/connect", rig.Cookie, new Dictionary<string, object?>
        {
            ["action"] = "link", ["form_token"] = token, ["app"] = q["app"], ["want"] = q["want"], ["code_challenge_method"] = "S256", ["return"] = q["return"], ["state"] = q["state"], ["code_challenge"] = q["code_challenge"],
            ["signin_redirect"] = q["signin_redirect"], ["signin_roles"] = q["signin_roles"], ["ai"] = false, ["tools"] = true, ["signIn"] = true,
        }), TestContext.Current.CancellationToken);
        return (res, await Json(res));
    }

    // ---------------------------------------------------------------- Der Ablauf

    [Fact]
    public async Task The_scope_tools_is_asked_for_with_want_shown_as_a_pre_ticked_tick_and_given_only_when_ticked()
    {
        await using var rig = await Start();
        var ask = NewAsk(signIn: true, tweak: q => q["want"] = "signin,tools");
        var page = System.Net.WebUtility.HtmlDecode(await Html(await rig.Http.SendAsync(Page(ask.Url, rig.Cookie), TestContext.Current.CancellationToken)));
        Assert.Contains("Werkzeuge für KI-Agenten (über die KI-App)", page);
        Assert.Contains("name=\"tools\"", page);
        Assert.Contains("name=\"tools\" checked", page);                                                        // vorab angehakt, die Person kann abwaehlen
        Assert.DoesNotContain("Werkzeuge für KI-Agenten", System.Net.WebUtility.HtmlDecode(await Html(await rig.Http.SendAsync(Page(NewAsk(signIn: false, name: "Other", tweak: q => q["want"] = "ai").Url, rig.Cookie), TestContext.Current.CancellationToken))));   // ohne want=tools keine Zeile

        // abgewaehlt: das Recht fehlt
        var (res, _) = await ConfirmAsync(rig, ask, new { tools = false });
        Assert.Equal(HttpStatusCode.OK, res.StatusCode);
        Assert.DoesNotContain("tools", await rig.Db.ScalarAsync<string>("select array_to_string(scopes, ',') from ai_apps order by created_at desc limit 1"));

        // angehakt: das Recht ist da und der Besitzer der Zugaenge gesetzt; das erneute Verbinden ohne Haken nimmt es nicht mehr weg
        var (res2, _) = await ConfirmAsync(rig, ask, new { tools = true });
        Assert.Equal(HttpStatusCode.OK, res2.StatusCode);
        Assert.Contains("tools", await rig.Db.ScalarAsync<string>("select array_to_string(scopes, ',') from ai_apps order by created_at desc limit 1"));
        Assert.True(await rig.Db.ScalarAsync<bool>("select owner_id is not null from ai_apps order by created_at desc limit 1"));
        var (res3, _) = await ConfirmAsync(rig, ask, new { tools = false });
        Assert.Equal(HttpStatusCode.OK, res3.StatusCode);
        Assert.Contains("tools", await rig.Db.ScalarAsync<string>("select array_to_string(scopes, ',') from ai_apps order by created_at desc limit 1"));      // seit CONTRACT-03 nie weniger: abwaehlen entzieht nichts mehr
    }

    private static async Task<(HttpResponseMessage Res, JsonElement Body)> SubmitAsync(OidcRig rig, Ask ask, string token, object choice, string? language = null)
    {
        var q = System.Web.HttpUtility.ParseQueryString(ask.Url[(ask.Url.IndexOf('?') + 1)..]);
        var body = new Dictionary<string, object?>
        {
            ["action"] = "link", ["form_token"] = token, ["app"] = q["app"], ["want"] = q["want"], ["code_challenge_method"] = "S256", ["return"] = q["return"], ["state"] = q["state"], ["code_challenge"] = q["code_challenge"],
            ["daily"] = 1000, ["monthly"] = 5000,
        };
        foreach (var p in choice.GetType().GetProperties()) body[p.Name] = p.GetValue(choice);
        var req = Req(HttpMethod.Post, "/connect", rig.Cookie, body);
        if (language is not null) req.Headers.Add("Accept-Language", language);
        var res = await rig.Http.SendAsync(req, TestContext.Current.CancellationToken);
        return (res, await Json(res));
    }

    [Fact]
    public async Task The_notify_tick_is_active_pre_ticked_and_brings_the_sign_in_with_it_and_without_a_sign_in_request_there_is_no_tick()
    {
        await using var rig = await Start();
        var ask = NewAsk(signIn: true, tweak: q => q["want"] = "ai,signin,notify");
        var page = System.Net.WebUtility.HtmlDecode(await Html(await rig.Http.SendAsync(Page(ask.Url, rig.Cookie), TestContext.Current.CancellationToken)));
        Assert.Contains("name=\"notify\" checked", page);                                       // aktiv und vorab angehakt, nicht mehr grau
        Assert.Contains("Meldungen der App", page.Replace("Messages from the app", "Meldungen der App"));
        // nur der Haken Meldungen: die Anmeldung wird mit eingerichtet (ohne sie erreichte die App nie jemanden)
        var (res, _) = await ConfirmAsync(rig, ask, new { ai = false, signIn = false, notify = true });
        Assert.Equal(HttpStatusCode.OK, res.StatusCode);
        Assert.Equal("signin,notify", await rig.Db.ScalarAsync<string>("select array_to_string(scopes, ',') from ai_apps order by created_at desc limit 1"));
        Assert.Equal(1L, await rig.Db.ScalarAsync<long>("select count(*) from oidc_apps"));
        // abgewaehlt und nichts anderes: nichts gewaehlt
        var (res2, _) = await ConfirmAsync(rig, NewAsk(signIn: true, name: "Zwei", tweak: q => q["want"] = "signin,notify"), new { ai = false, signIn = false, notify = false });
        Assert.Equal(HttpStatusCode.BadRequest, res2.StatusCode);
        // die App verlangt keine Anmeldung: der Haken ist grau, und ein Versuch wird abgelehnt
        var askNoSignIn = NewAsk(signIn: false, name: "Drei", tweak: q => q["want"] = "ai,notify");
        var page2 = System.Net.WebUtility.HtmlDecode(await Html(await rig.Http.SendAsync(Page(askNoSignIn.Url, rig.Cookie), TestContext.Current.CancellationToken)));
        Assert.DoesNotContain("name=\"notify\"", page2);
        Assert.Contains("nicht möglich", page2.Replace("not possible", "nicht möglich"));
        var (res3, body3) = await ConfirmAsync(rig, askNoSignIn, new { notify = true });
        Assert.Equal(HttpStatusCode.BadRequest, res3.StatusCode);
        Assert.Contains("Anmeldung", body3.GetProperty("error").GetString());
    }

    [Fact]
    public async Task A_connect_with_only_the_tools_tick_is_allowed_and_gives_a_key_with_only_that_scope()
    {
        await using var rig = await Start();
        var ask = NewAsk(signIn: false, tweak: q => q["want"] = "tools");
        var (res, _) = await ConfirmAsync(rig, ask, new { ai = false, signIn = false, tools = true });
        Assert.Equal(HttpStatusCode.OK, res.StatusCode);
        Assert.Equal("tools", await rig.Db.ScalarAsync<string>("select array_to_string(scopes, ',') from ai_apps order by created_at desc limit 1"));
        Assert.True(await rig.Db.ScalarAsync<bool>("select owner_id is not null from ai_apps order by created_at desc limit 1"));
        // ohne das Recht in want zaehlt der Haken nicht: dann ist nichts gewaehlt
        var ask2 = NewAsk(signIn: false, name: "Other", tweak: q => q["want"] = "ai");
        var (res2, _) = await ConfirmAsync(rig, ask2, new { ai = false, signIn = false, tools = true });
        Assert.Equal(HttpStatusCode.BadRequest, res2.StatusCode);
    }

    [Fact]
    public async Task A_refused_submit_gives_a_fresh_form_token_so_the_second_try_is_not_expired_and_the_message_follows_the_language_of_the_page()
    {
        await using var rig = await Start();
        var ask = NewAsk(signIn: false, tweak: q => q["want"] = "ai,tools");
        await Fresh(rig, true);
        var html = await Html(await rig.Http.SendAsync(Page(ask.Url, rig.Cookie), TestContext.Current.CancellationToken));
        var token = FormToken(html);

        // nichts gewaehlt: abgelehnt, englisch auf Wunsch der Seite, mit frischem Zeichen
        var (refused, body) = await SubmitAsync(rig, ask, token, new { ai = false, signIn = false, tools = false }, "en");
        Assert.Equal(HttpStatusCode.BadRequest, refused.StatusCode);
        Assert.StartsWith("Pick at least one", body.GetProperty("error").GetString());
        var fresh = body.GetProperty("form_token").GetString()!;
        Assert.NotEqual(token, fresh);

        // das alte Zeichen ist verbraucht, das frische gilt: der zweite Versuch geht durch
        var (old, oldBody) = await SubmitAsync(rig, ask, token, new { ai = true, signIn = false, tools = false }, "en");
        Assert.Equal(HttpStatusCode.BadRequest, old.StatusCode);
        Assert.StartsWith("The page has expired", oldBody.GetProperty("error").GetString());
        await Fresh(rig, true);
        var again = await Html(await rig.Http.SendAsync(Page(ask.Url, rig.Cookie), TestContext.Current.CancellationToken));
        var (_, again2) = await SubmitAsync(rig, ask, FormToken(again), new { ai = false, signIn = false, tools = false });       // deutsch ohne Accept-Language
        Assert.StartsWith("Mindestens eines wählen", again2.GetProperty("error").GetString());
        await Fresh(rig, true);
        var (ok, _) = await SubmitAsync(rig, ask, again2.GetProperty("form_token").GetString()!, new { ai = false, signIn = false, tools = true });
        Assert.Equal(HttpStatusCode.OK, ok.StatusCode);
    }

    [Fact]
    public async Task Linking_creates_the_entries_hands_the_keys_over_once_and_keeps_no_key_in_clear_text_anywhere()
    {
        await using var rig = await Start();
        var ask = NewAsk();
        var page = System.Net.WebUtility.HtmlDecode(await Html(await rig.Http.SendAsync(Page(ask.Url, rig.Cookie), TestContext.Current.CancellationToken)));
        Assert.Contains("https://app.example", page);                                                        // der Ursprung steht da
        Assert.Contains("member, viewer", page);                                                             // die vorgeschlagenen Rollen
        Assert.Contains("kommt später", page);                                                               // notify und bindings sind grau
        Assert.DoesNotContain("name=\"private\"", page);                                                     // eine Adresse im Internet braucht den Haken nicht

        var (res, body) = await ConfirmAsync(rig, ask);
        Assert.Equal(HttpStatusCode.OK, res.StatusCode);
        var q = Location(body);
        Assert.StartsWith(Return + "?", body.GetProperty("location").GetString());
        Assert.Equal(ask.State, q["state"]);
        var code = q["code"];

        // der Code steht nur als Hash in der Datenbank, die Schluessel liegen bis zum Austausch verschluesselt
        Assert.Equal(1L, await rig.Db.ScalarAsync<long>("select count(*) from app_link_codes where hash = $1 and payload is not null", OidcRules.Hash(code)));
        Assert.Equal(0L, await rig.Db.ScalarAsync<long>("select count(*) from app_link_codes where hash = $1", code));

        var ex = await Exchange(rig, code, ask.Verifier);
        Assert.Equal(HttpStatusCode.OK, ex.StatusCode);
        Assert.Equal("no-store", ex.Headers.CacheControl?.ToString());
        var t = await Json(ex);
        var key = t.GetProperty("key").GetString()!;
        var secret = t.GetProperty("signin").GetProperty("clientSecret").GetString()!;
        Assert.StartsWith("jos_ai_", key);
        Assert.Equal(["signin", "tools"], t.GetProperty("scopes").EnumerateArray().Select(e => e.GetString()).ToArray());       // jedes gewaehrte Recht, signin eingeschlossen
        Assert.Equal("http://localhost", t.GetProperty("base").GetString());           // die oeffentliche Adresse, keine innere
        Assert.Equal("http://localhost", t.GetProperty("signin").GetProperty("issuer").GetString());
        var clientId = t.GetProperty("signin").GetProperty("clientId").GetString()!;

        // die Eintraege: KI mit dem Recht ai, die App der Anmelde-Zentrale mit den vorgeschlagenen Rollen und den Adressen
        Assert.Equal("signin,tools", await rig.Db.ScalarAsync<string>("select array_to_string(scopes, ',') from ai_apps where name = 'Calendar'"));
        Assert.Equal("member,viewer", await rig.Db.ScalarAsync<string>("select array_to_string(roles, ',') from oidc_apps where client_id = $1", clientId));
        Assert.Equal("https://app.example/cb", await rig.Db.ScalarAsync<string>("select redirect_uris[1] from oidc_apps where client_id = $1", clientId));
        Assert.Equal(t.GetProperty("appId").GetGuid(), await rig.Db.ScalarAsync<Guid>("select id from app_links where origin = $1", Origin));
        // der Schluessel der App oeffnet die KI-API (ausgeschaltet: 503, nicht 401); das Geheimnis passt zum Hash
        Assert.Equal(HttpStatusCode.OK, await Probe(rig, key));
        Assert.Equal(OidcRules.Hash(secret), await rig.Db.ScalarAsync<string>("select secret_hash from oidc_apps where client_id = $1", clientId));

        // nirgends im Klartext: nicht in der Datenbank, nicht im Verlauf
        var dump = await DumpAsync(rig);
        foreach (var plain in new[] { code, key, secret, ask.Verifier }) Assert.DoesNotContain(plain, dump);
        Assert.Equal(1L, await rig.Db.ScalarAsync<long>("select count(*) from app_link_codes where payload is null and delivered"));          // geleert
        Assert.Equal(1L, await rig.Db.ScalarAsync<long>("select count(*) from security_audit where event = 'app.connect'"));
        Assert.Equal(1L, await rig.Db.ScalarAsync<long>("select count(*) from security_audit where event = 'app.connect.done'"));
    }

    internal static HttpRequestMessage Bearer(HttpMethod m, string url, string key)
    {
        var req = new HttpRequestMessage(m, url);
        req.Headers.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", key);
        return req;
    }

    internal static async Task<string> DumpAsync(OidcRig rig)
    {
        var sb = new StringBuilder();
        await using var tables = rig.Db.Data.CreateCommand("select table_name from information_schema.tables where table_schema = current_schema()");
        var names = new List<string>();
        await using (var r = await tables.ExecuteReaderAsync(TestContext.Current.CancellationToken)) while (await r.ReadAsync(TestContext.Current.CancellationToken)) names.Add(r.GetString(0));
        foreach (var n in names)
        {
            await using var cmd = rig.Db.Data.CreateCommand($"select row_to_json(t)::text from \"{n}\" t");
            await using var r = await cmd.ExecuteReaderAsync(TestContext.Current.CancellationToken);
            while (await r.ReadAsync(TestContext.Current.CancellationToken)) sb.AppendLine(n + ": " + r.GetString(0));
        }
        return sb.ToString();
    }

    [Fact]
    public async Task Cancelling_redirects_with_access_denied_and_creates_nothing()
    {
        await using var rig = await Start();
        var ask = NewAsk();
        var (res, body) = await ConfirmAsync(rig, ask, action: "deny");
        Assert.Equal(HttpStatusCode.OK, res.StatusCode);
        var q = Location(body);
        Assert.Equal("access_denied", q["error"]); Assert.Equal("http://localhost", q["iss"]); Assert.Equal(ask.State, q["state"]); Assert.False(q.ContainsKey("code"));
        Assert.StartsWith(Return + "?", body.GetProperty("location").GetString());
        Assert.Equal(0L, await rig.Db.ScalarAsync<long>("select count(*) from app_links"));
        Assert.Equal(0L, await rig.Db.ScalarAsync<long>("select count(*) from ai_apps"));
        Assert.Equal(0L, await rig.Db.ScalarAsync<long>("select count(*) from oidc_apps"));
    }

    [Fact]
    public async Task The_form_token_belongs_to_the_session_and_works_once_and_the_fields_are_checked_again_on_the_server()
    {
        await using var rig = await Start();
        var ask = NewAsk();
        var (res, body) = await ConfirmAsync(rig, ask, token: "gefaelscht");
        Assert.Equal(HttpStatusCode.BadRequest, res.StatusCode);
        Assert.Equal(0L, await rig.Db.ScalarAsync<long>("select count(*) from app_links"));

        // eine fremde Adresse im Feld return (der Browser koennte veraendert sein): die Pruefung gilt auch hier
        var (res2, _) = await ConfirmAsync(rig, ask, choice: new { signin_redirect = "https://evil.example/cb" });
        Assert.Equal(HttpStatusCode.BadRequest, res2.StatusCode);
        Assert.Equal(0L, await rig.Db.ScalarAsync<long>("select count(*) from ai_apps"));

        // ein Einmal-Zeichen gilt einmal
        var page = await Html(await rig.Http.SendAsync(Page(ask.Url, rig.Cookie), TestContext.Current.CancellationToken));
        var token = FormToken(page);
        Assert.Equal(HttpStatusCode.OK, (await ConfirmAsyncRaw(rig, ask, token)).Item1.StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await ConfirmAsyncRaw(rig, ask, token)).Item1.StatusCode);
    }

    // ---------------------------------------------------------------- Der Austausch

    [Fact]
    public async Task A_wrong_verifier_or_return_address_or_a_made_up_code_fails_with_invalid_grant_and_burns_the_code()
    {
        await using var rig = await Start();
        var ask = NewAsk();
        var (_, confirmed) = await ConfirmAsync(rig, ask);
        var code = Location(confirmed)["code"];

        async Task<string> Err(HttpResponseMessage r) { Assert.Equal(HttpStatusCode.BadRequest, r.StatusCode); return (await Json(r)).GetProperty("error").GetProperty("code").GetString()!; }
        Assert.Equal("invalid_grant", await Err(await Exchange(rig, code, OidcRig.NewVerifier())));            // falscher Verifier: der Code ist damit verbraucht
        Assert.Equal("invalid_grant", await Err(await Exchange(rig, code, ask.Verifier)));                    // auch der richtige geht nun nicht mehr
        Assert.Equal("invalid_grant", await Err(await Exchange(rig, "made-up-code", ask.Verifier)));
        Assert.Equal("invalid_request", await Err(await Exchange(rig, null, null)));            // kaputte Anfrage: invalid_request, ohne Zaehler

        var ask2 = NewAsk(name: "Second");
        var (_, c2) = await ConfirmAsync(rig, ask2);
        Assert.Equal("invalid_grant", await Err(await Exchange(rig, Location(c2)["code"], ask2.Verifier, "https://app.example/other")));     // andere Rueckkehr-Adresse
        Assert.Equal("invalid_grant", await Err(await Exchange(rig, Location(c2)["code"], ask2.Verifier)));
        Assert.Equal(0L, await rig.Db.ScalarAsync<long>("select count(*) from app_link_codes where payload is not null and used_at is not null"));          // ein abgelehnter Code gibt nichts mehr her
        Assert.True(await rig.Db.ScalarAsync<long>("select count(*) from security_audit where event = 'app.connect.failed'") >= 4);
    }

    [Fact]
    public async Task A_code_expires_after_60_seconds()
    {
        var time = new ManualTime(DateTimeOffset.UtcNow);
        await using var rig = await Start(time);
        var ask = NewAsk();
        var (_, confirmed) = await ConfirmAsync(rig, ask);
        var code = Location(confirmed)["code"];
        time.Advance(TimeSpan.FromSeconds(61));
        var res = await Exchange(rig, code, ask.Verifier);
        Assert.Equal(HttpStatusCode.BadRequest, res.StatusCode);
        Assert.Equal("invalid_grant", (await Json(res)).GetProperty("error").GetProperty("code").GetString());

        // knapp vor Ablauf geht es
        var ask2 = NewAsk(name: "Again");
        var (_, c2) = await ConfirmAsync(rig, ask2);
        time.Advance(TimeSpan.FromSeconds(59));
        Assert.Equal(HttpStatusCode.OK, (await Exchange(rig, Location(c2)["code"], ask2.Verifier)).StatusCode);
    }

    [Fact]
    public async Task A_second_use_of_a_code_fails_and_revokes_what_the_code_created()
    {
        await using var rig = await Start();
        var ask = NewAsk();
        var (code, t) = await LinkAsync(rig, ask);
        var key = t.GetProperty("key").GetString()!;
        var clientId = t.GetProperty("signin").GetProperty("clientId").GetString()!;
        Assert.Equal(HttpStatusCode.OK, await Probe(rig, key));

        var again = await Exchange(rig, code, ask.Verifier);
        Assert.Equal(HttpStatusCode.BadRequest, again.StatusCode);
        Assert.Equal("invalid_grant", (await Json(again)).GetProperty("error").GetProperty("code").GetString());
        // der Schluessel und das Geheimnis, die der Code geschaffen hat, gelten nicht mehr
        Assert.Equal(HttpStatusCode.Unauthorized, await Probe(rig, key));
        Assert.False(await rig.Db.ScalarAsync<bool>("select enabled from oidc_apps where client_id = $1", clientId));
        Assert.False(await rig.Db.ScalarAsync<bool>("select active from ai_apps where name = 'Calendar'"));
        Assert.True(await rig.Db.ScalarAsync<long>("select count(*) from security_audit where event = 'app.connect.failed' and detail like 'Code wiederverwendet, widerrufen%'") == 1);
    }

    [Fact]
    public async Task Wrong_tries_are_limited_per_address_before_anything_is_compared_so_even_the_right_code_is_refused()
    {
        await using var rig = await Start();
        var ask = NewAsk();
        var (_, confirmed) = await ConfirmAsync(rig, ask);
        var code = Location(confirmed)["code"];
        for (var i = 0; i < 20; i++) Assert.Equal(HttpStatusCode.BadRequest, (await Exchange(rig, "falsch-" + i, ask.Verifier)).StatusCode);
        var blocked = await Exchange(rig, code, ask.Verifier);                                                // jetzt der richtige Code: erst warten
        Assert.Equal(HttpStatusCode.TooManyRequests, blocked.StatusCode);
        Assert.Equal("rate_limited", (await Json(blocked)).GetProperty("error").GetProperty("code").GetString());
        Assert.True(blocked.Headers.Contains("Retry-After"));
        Assert.Equal(1L, await rig.Db.ScalarAsync<long>("select count(*) from app_link_codes where used_at is null"));              // der Code wurde nicht einmal angefasst
        // die Sperre der KI-Schluessel ist eine andere: sie trifft die Schluessel der KI-API nicht
        Assert.Equal(HttpStatusCode.Unauthorized, await Probe(rig, "jos_ai_falsch"));
    }

    // ---------------------------------------------------------------- Erneut verbinden, die lokale Adresse, Entkoppeln

    [Fact]
    public async Task Linking_the_same_origin_again_keeps_the_key_and_the_entries_and_the_answer_has_no_key()
    {
        await using var rig = await Start();
        var (_, first) = await LinkAsync(rig, NewAsk());
        var oldKey = first.GetProperty("key").GetString()!;
        Assert.False(first.TryGetProperty("keyKept", out _));                      // der erste Austausch bringt den Schluessel
        await Fresh(rig, true);  // Verbinden hat die Freigabe verbraucht
        var ask = NewAsk();
        var html = await Html(await rig.Http.SendAsync(Page(ask.Url, rig.Cookie), TestContext.Current.CancellationToken));
        Assert.Contains("schon verbunden", html); Assert.Contains("Rechte danach", html); Assert.Contains("App bleibt", html);

        var (_, second) = await LinkAsync(rig, ask, keyKeep: "1", bearer: oldKey);
        Assert.Equal(first.GetProperty("appId").GetGuid(), second.GetProperty("appId").GetGuid());
        Assert.False(second.TryGetProperty("key", out _));                          // nie ein alter Schluessel noch einmal (es liegen nur Hashes vor)
        Assert.True(second.GetProperty("keyKept").GetBoolean());
        Assert.Equal(HttpStatusCode.OK, await Probe(rig, oldKey));                  // die alte Kopie der App gilt weiter
        Assert.NotEqual(first.GetProperty("signin").GetProperty("clientSecret").GetString(), second.GetProperty("signin").GetProperty("clientSecret").GetString());   // das Geheimnis der Anmeldung bekommt die App neu mit
        Assert.Equal(1L, await rig.Db.ScalarAsync<long>("select count(*) from ai_apps"));
        Assert.Equal(1L, await rig.Db.ScalarAsync<long>("select count(*) from oidc_apps"));
        Assert.Equal(1L, await rig.Db.ScalarAsync<long>("select count(*) from app_links"));
        Assert.Equal(1L, await rig.Db.ScalarAsync<long>("select count(*) from security_audit where event = 'app.reconnect'"));
    }

    [Fact]
    public async Task An_added_scope_keeps_the_old_key_working_and_scopes_never_shrink_on_a_reconnect()
    {
        await using var rig = await Start();
        var (_, first) = await LinkAsync(rig, NewAsk(signIn: false));
        var key = first.GetProperty("key").GetString()!;
        // das Anmelden kommt dazu: der alte Schluessel gilt weiter und traegt jetzt beides
        var (_, second) = await LinkAsync(rig, NewAsk(signIn: true), new { tools = true }, "1", key);
        Assert.False(second.TryGetProperty("key", out _));
        Assert.Contains("signin", second.GetProperty("scopes").EnumerateArray().Select(e => e.GetString()));
        Assert.Contains("tools", second.GetProperty("scopes").EnumerateArray().Select(e => e.GetString()));
        Assert.Equal(HttpStatusCode.OK, await Probe(rig, key));
        // eine Anfrage mit weniger Rechten und ohne Haken verkleinert nichts, auch das Anmelden bleibt
        var (_, third) = await LinkAsync(rig, NewAsk(signIn: false), null, "1", key);
        Assert.Equal(["signin", "tools"], Scopes(third));
        Assert.Equal(JsonValueKind.Null, third.GetProperty("signin").ValueKind);
        Assert.True(await rig.Db.ScalarAsync<bool>("select enabled from oidc_apps"));
        Assert.Equal(HttpStatusCode.OK, await Probe(rig, key));
        Assert.Equal(1L, await rig.Db.ScalarAsync<long>("select count(*) from app_links"));
    }

    private static string[] Scopes(JsonElement j) => [.. j.GetProperty("scopes").EnumerateArray().Select(e => e.GetString()!).Where(x => x != "statements")];      // statements is the AI app's key only

    [Fact]
    public async Task Without_the_marker_a_reconnect_gives_a_fresh_key_and_the_scopes_still_grow_and_bad_markers_are_refused()
    {
        await using var rig = await Start();
        var (_, first) = await LinkAsync(rig, NewAsk(signIn: false));
        var key = first.GetProperty("key").GetString()!;
        await Fresh(rig, true);
        var (_, second) = await LinkAsync(rig, NewAsk(signIn: true), new { tools = true });            // kein Marker: wie vor CONTRACT-03
        var fresh = second.GetProperty("key").GetString()!;
        Assert.NotEqual(key, fresh);
        Assert.False(second.TryGetProperty("keyKept", out _));
        Assert.Equal(["signin", "tools"], Scopes(second));                                      // die Rechte bleiben die Summe
        Assert.Equal(HttpStatusCode.Unauthorized, await Probe(rig, key));
        Assert.Equal(HttpStatusCode.OK, await Probe(rig, fresh));

        // ein Marker ausser 1 ist ein Fehler der App (400), der Code bleibt unberuehrt
        await Fresh(rig, true);
        var ask = NewAsk(signIn: false);
        var (_, body) = await ConfirmAsync(rig, ask, null);
        var code = Location(body)["code"];
        foreach (var bad in new[] { "0", "true", "", "2", "11" })
            Assert.Equal(HttpStatusCode.BadRequest, (await Exchange(rig, code, ask.Verifier, Return, bad, fresh)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await Exchange(rig, code, ask.Verifier)).StatusCode);       // der Code gilt noch
    }

    [Fact]
    public async Task The_marker_alone_keeps_nothing_a_wrong_missing_other_or_revoked_bearer_gets_a_fresh_key()
    {
        await using var rig = await Start();
        var (_, first) = await LinkAsync(rig, NewAsk(signIn: false));
        var key = first.GetProperty("key").GetString()!;
        await Fresh(rig, true);
        var (_, other) = await LinkAsync(rig, NewAsk(signIn: false, name: "Other", tweak: q => q["return"] = "https://other.example/linked"));
        var otherKey = other.GetProperty("key").GetString()!;

        foreach (var proof in new string?[] { null, "jos_ai_falsch", otherKey })                      // fehlt, falsch, der Schluessel einer anderen App
        {
            await Fresh(rig, true);
            var (_, again) = await LinkAsync(rig, NewAsk(signIn: false), null, "1", proof);
            Assert.False(again.TryGetProperty("keyKept", out _));
            key = again.GetProperty("key").GetString()!;                                              // ein neuer Schluessel, der jetzt gilt
            Assert.Equal(HttpStatusCode.OK, await Probe(rig, key));
        }
        Assert.Equal(HttpStatusCode.OK, await Probe(rig, otherKey));                                  // die andere App blieb unberuehrt

        // ein widerrufener Schluessel (Entkoppeln) ist kein Beweis; die erneuerte Verbindung hat nur die Rechte dieser Anfrage
        var (_, third) = await LinkAsync(rig, NewAsk(signIn: true), new { tools = true }, null, null);
        var thirdKey = third.GetProperty("key").GetString()!;
        Assert.Equal(HttpStatusCode.NoContent, (await rig.Http.SendAsync(Bearer(HttpMethod.Delete, "/api/connect/me", thirdKey), TestContext.Current.CancellationToken)).StatusCode);
        await Fresh(rig, true);
        var (_, renewed) = await LinkAsync(rig, NewAsk(signIn: false), new { tools = true }, "1", thirdKey);
        Assert.False(renewed.TryGetProperty("keyKept", out _));
        Assert.NotEqual(thirdKey, renewed.GetProperty("key").GetString());
        Assert.Equal(["tools"], Scopes(renewed));                                                    // was zurueckgenommen war, kommt nicht wieder
    }

    [Fact]
    public async Task The_union_is_cut_to_the_scopes_the_hub_still_offers_and_newKey_narrows_to_this_grant()
    {
        await using var rig = await Start();
        var (_, first) = await LinkAsync(rig, NewAsk(signIn: true), new { tools = true });
        var key = first.GetProperty("key").GetString()!;
        await rig.Db.ExecAsync("alter table ai_apps drop constraint ai_apps_scopes_check");            // nur fuer diesen Test: so liegt ein Recht vor, das JulOS nicht mehr anbietet
        await rig.Db.ExecAsync("update ai_apps set scopes = array['tools','signin','ai']");           // 'ai' bietet JulOS nicht mehr an
        await Fresh(rig, true);
        var (_, kept) = await LinkAsync(rig, NewAsk(signIn: false), null, "1", key);
        Assert.Equal(["signin", "tools"], Scopes(kept));
        Assert.DoesNotContain("ai", await rig.Db.ScalarAsync<string>("select array_to_string(scopes, ',') from ai_apps"));

        await Fresh(rig, true);
        var (_, narrowed) = await LinkAsync(rig, NewAsk(signIn: false, tweak: q => q["newKey"] = "1"), new { tools = true }, "1", key);   // newKey: nur diese Anfrage, der Marker hilft nicht
        Assert.NotNull(narrowed.GetProperty("key").GetString());
        Assert.False(narrowed.TryGetProperty("keyKept", out _));
        Assert.Equal(["tools"], Scopes(narrowed));                                                   // signin ist weg: nur das, was diese Anfrage angehakt hat
    }

    [Fact]
    public async Task A_replayed_code_that_kept_the_key_takes_nothing_back_but_one_that_made_a_key_does()
    {
        await using var rig = await Start();
        var (_, first) = await LinkAsync(rig, NewAsk());
        var key = first.GetProperty("key").GetString()!;
        await Fresh(rig, true);
        var ask = NewAsk();
        var (_, body) = await ConfirmAsync(rig, ask, null);
        var code = Location(body)["code"];
        var kept = await Exchange(rig, code, ask.Verifier, Return, "1", key);
        Assert.True((await Json(kept)).GetProperty("keyKept").GetBoolean());
        Assert.Equal(0L, await rig.Db.ScalarAsync<long>("select count(*) from app_link_codes where hash = $1 and made_key", OidcRules.Hash(code)));
        // mit Beweis noch einmal vorgelegt: ungueltig, aber nichts wird widerrufen
        Assert.Equal(HttpStatusCode.BadRequest, (await Exchange(rig, code, ask.Verifier, Return, "1", key)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, await Probe(rig, key));

        // ein Code, der einen Schluessel schuf, widerruft bei einer Wiederholung mit Beweis wie bisher
        await Fresh(rig, true);
        var ask2 = NewAsk();
        var (_, b2) = await ConfirmAsync(rig, ask2, null);
        var code2 = Location(b2)["code"];
        var made = await Json(await Exchange(rig, code2, ask2.Verifier));
        var madeKey = made.GetProperty("key").GetString()!;
        Assert.Equal(HttpStatusCode.OK, await Probe(rig, madeKey));
        Assert.Equal(HttpStatusCode.BadRequest, (await Exchange(rig, code2, ask2.Verifier)).StatusCode);
        Assert.NotEqual(HttpStatusCode.OK, await Probe(rig, madeKey));
    }

    [Fact]
    public async Task A_start_with_a_newKey_other_than_1_is_a_400_page()
    {
        await using var rig = await Start();
        var res = await rig.Http.SendAsync(Page(NewAsk(tweak: q => q["newKey"] = "true").Url, rig.Cookie), TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.BadRequest, res.StatusCode);
    }

    [Fact]
    public async Task The_start_with_newKey_rotates_the_key_and_the_old_one_is_refused_and_the_page_says_so()
    {
        await using var rig = await Start();
        var (_, first) = await LinkAsync(rig, NewAsk());
        var oldKey = first.GetProperty("key").GetString()!;
        await Fresh(rig, true);
        var ask = NewAsk(tweak: q => q["newKey"] = "1");
        Assert.Contains("App bekommt einen neuen", await Html(await rig.Http.SendAsync(Page(ask.Url, rig.Cookie), TestContext.Current.CancellationToken)));
        var (_, second) = await LinkAsync(rig, ask);
        var newKey = second.GetProperty("key").GetString()!;
        Assert.NotEqual(oldKey, newKey);
        Assert.False(second.TryGetProperty("keyKept", out _));
        Assert.Equal(HttpStatusCode.Unauthorized, await Probe(rig, oldKey));
        Assert.Equal(HttpStatusCode.OK, await Probe(rig, newKey));
        Assert.Equal(1L, await rig.Db.ScalarAsync<long>("select count(*) from ai_apps"));
    }

    [Fact]
    public async Task Unlinking_and_then_connecting_gives_a_fresh_key_and_only_the_ticked_scopes()
    {
        await using var rig = await Start();
        var (_, first) = await LinkAsync(rig, NewAsk());
        var oldKey = first.GetProperty("key").GetString()!;
        Assert.Equal(HttpStatusCode.NoContent, (await rig.Http.SendAsync(Bearer(HttpMethod.Delete, "/api/connect/me", oldKey), TestContext.Current.CancellationToken)).StatusCode);
        var (_, second) = await LinkAsync(rig, NewAsk(signIn: false), new { tools = true });
        var key = second.GetProperty("key").GetString()!;
        Assert.NotEqual(oldKey, key);
        Assert.False(second.TryGetProperty("keyKept", out _));
        Assert.Equal(["tools"], second.GetProperty("scopes").EnumerateArray().Select(e => e.GetString()).ToArray());      // kleiner wird es nur ueber Entkoppeln und neu Verbinden
        Assert.Equal(HttpStatusCode.Unauthorized, await Probe(rig, oldKey));
        Assert.Equal(HttpStatusCode.OK, await Probe(rig, key));
    }

    [Fact]
    public async Task A_back_channel_address_on_the_local_network_needs_the_tick_and_one_that_is_never_allowed_is_refused()
    {
        await using var rig = await OidcRig.CreateAsync(publicUrl: "https://julos.example");           // ein Aussteller im Netz: nur mit dem Haken geht das lokale Netz
        await Fresh(rig, true);
        Action<Dictionary<string, string?>> lan = q => q["signin_backchannel_logout"] = "https://192.168.1.10/logout";
        // die Adresse muss denselben Ursprung haben wie return: hier liegt auch die App im lokalen Netz
        Action<Dictionary<string, string?>> sameLan = q => { lan(q); q["return"] = "https://192.168.1.10/linked"; q["signin_redirect"] = "https://192.168.1.10/cb"; q["signin_post_logout"] = null; };
        var ask = NewAsk(tweak: sameLan);
        var page = await Html(await rig.Http.SendAsync(Page(ask.Url, rig.Cookie), TestContext.Current.CancellationToken));
        Assert.Contains("name=\"private\"", page);                                                           // das Haekchen wird angeboten, aus

        var (without, _) = await ConfirmAsync(rig, ask, new { @private = false });
        Assert.Equal(HttpStatusCode.BadRequest, without.StatusCode);                                         // ohne Haken lehnt die Anmelde-Zentrale die Adresse ab
        Assert.Equal(0L, await rig.Db.ScalarAsync<long>("select count(*) from ai_apps"));
        var (with, _) = await ConfirmAsync(rig, ask, new { @private = true });
        Assert.Equal(HttpStatusCode.OK, with.StatusCode);
        Assert.True(await rig.Db.ScalarAsync<bool>("select backchannel_private from oidc_apps"));
    }

    [Fact]
    public async Task The_app_can_unlink_itself_with_its_key_even_without_the_ai_scope_and_a_wrong_key_does_nothing()
    {
        await using var rig = await Start();
        var (_, t) = await LinkAsync(rig, NewAsk());
        var key = t.GetProperty("key").GetString()!;
        var clientId = t.GetProperty("signin").GetProperty("clientId").GetString()!;

        async Task<HttpStatusCode> Delete(string? k) => (await rig.Http.SendAsync(k is null ? new HttpRequestMessage(HttpMethod.Delete, "/api/connect/me") : Bearer(HttpMethod.Delete, "/api/connect/me", k), TestContext.Current.CancellationToken)).StatusCode;
        Assert.Equal(HttpStatusCode.Unauthorized, await Delete(null));
        Assert.Equal(HttpStatusCode.Unauthorized, await Delete("jos_ai_falsch"));
        Assert.True(await rig.Db.ScalarAsync<bool>("select enabled from oidc_apps"));

        Assert.Equal(HttpStatusCode.NoContent, await Delete(key));
        Assert.False(await rig.Db.ScalarAsync<bool>("select enabled from oidc_apps"));                       // die App der Anmelde-Zentrale ist gesperrt
        Assert.False(await rig.Db.ScalarAsync<bool>("select active from ai_apps"));
        Assert.Equal(HttpStatusCode.Unauthorized, await Probe(rig, key));   // der Schluessel ist ungueltig
        Assert.Equal(1L, await rig.Db.ScalarAsync<long>("select count(*) from security_audit where event = 'app.unconnect'"));
        Assert.Equal(1L, await rig.Db.ScalarAsync<long>("select count(*) from app_links where revoked_at is not null"));

        // ein Schluessel ohne das Recht ai kann sich trotzdem entkoppeln (die KI-API sagt zu ihm scope_missing)
        await Fresh(rig, true);  // Verbinden hat die Freigabe verbraucht
        var (madeApp, noAi) = await rig.Server.Services.GetRequiredService<JulOS.Backend.Data.AiAppStore>().CreateAsync("Nur-Mitteilungen", ["notify"], TestContext.Current.CancellationToken);
        Assert.NotNull(madeApp);
        Assert.Equal(HttpStatusCode.Forbidden, await Probe(rig, noAi!));
        Assert.Equal(HttpStatusCode.NoContent, await Delete(noAi!));
    }

    [Fact]
    public async Task Linking_without_sign_in_creates_only_the_key_and_linking_only_sign_in_still_hands_back_a_key_that_unlinks()
    {
        await using var rig = await Start();
        var (_, aiOnly) = await LinkAsync(rig, NewAsk(signIn: false, name: "Nur KI"));
        Assert.Equal(JsonValueKind.Null, aiOnly.GetProperty("signin").ValueKind);
        Assert.Equal(["tools"], aiOnly.GetProperty("scopes").EnumerateArray().Select(e => e.GetString()).ToArray());
        Assert.Equal("http://localhost", aiOnly.GetProperty("base").GetString());                         // nur der Ursprung, die Wege haengt der Client an
        Assert.Equal(0L, await rig.Db.ScalarAsync<long>("select count(*) from oidc_apps"));

        var ask = NewAsk(name: "Nur Anmeldung", tweak: q => { q["return"] = "https://other-app.example/linked"; q["signin_redirect"] = "https://other-app.example/cb"; q["signin_post_logout"] = null; q["signin_backchannel_logout"] = null; });
        var (_, signInOnly) = await LinkAsync(rig, ask, new { ai = false, tools = false });
        // auch bei nur "Anmelden" gibt es einen Schluessel (mit dem Recht signin): damit trennt sich die App; die KI-API verlangt ai
        var onlyKey = signInOnly.GetProperty("key").GetString()!;
        Assert.NotEqual(JsonValueKind.Null, signInOnly.GetProperty("signin").ValueKind);
        Assert.Equal(["signin"], signInOnly.GetProperty("scopes").EnumerateArray().Select(e => e.GetString()).ToArray());
        Assert.Equal(HttpStatusCode.Forbidden, await Probe(rig, onlyKey));     // scope_missing
        Assert.Equal(HttpStatusCode.NoContent, (await rig.Http.SendAsync(Bearer(HttpMethod.Delete, "/api/connect/me", onlyKey), TestContext.Current.CancellationToken)).StatusCode);
        Assert.Equal(1L, await rig.Db.ScalarAsync<long>("select count(*) from oidc_apps where not enabled"));                  // und sperrt die App der Anmelde-Zentrale

        // nichts angehakt: nichts zu verbinden
        var (none, _) = await ConfirmAsync(rig, NewAsk(name: "Leer", tweak: q => { q["return"] = "https://third.example/linked"; q["signin_redirect"] = "https://third.example/cb"; q["signin_post_logout"] = null; q["signin_backchannel_logout"] = null; }), new { ai = false, signIn = false, tools = false });
        Assert.Equal(HttpStatusCode.BadRequest, none.StatusCode);
    }

    // ---------------------------------------------------------------- Nachpruefung (Review)

    [Fact]
    public void The_origin_is_punycode_and_the_state_may_be_base64()
    {
        var latin = AppLinkRules.OriginOf("https://app.example/x");
        var cyrillic = AppLinkRules.OriginOf("https://\u0430pp.example/x");                   // kyrillisches a
        Assert.StartsWith("https://xn--", cyrillic);
        Assert.NotEqual(latin, cyrillic);
        Assert.Equal("https://app.example:8443", AppLinkRules.OriginOf("https://APP.example:8443/x"));
        Assert.Equal("http://[::1]:5000", AppLinkRules.OriginOf("http://[::1]:5000/x"));
        foreach (var state in new[] { "abc+def/ghi=jkl+mno/pqr=stu", new string('A', 22) + "==" })
            Assert.NotNull(AppLinkRules.Check("App", Return, "ai", state, OidcRules.S256("v" + new string('x', 30)), "S256", null, null, null, null).Request);
        Assert.Null(AppLinkRules.Check("App", Return, "ai", new string('a', 21) + " ", OidcRules.S256("v" + new string('x', 30)), "S256", null, null, null, null).Request);
        Assert.Null(AppLinkRules.Check("App", Return, "ai", new string('a', 21) + "&", OidcRules.S256("v" + new string('x', 30)), "S256", null, null, null, null).Request);
    }

    [Fact]
    public async Task The_page_shows_the_return_path_and_an_origin_in_punycode_and_a_known_origin_needs_a_tick_for_another_return_path()
    {
        await using var rig = await Start();
        // ein kyrillisches a: die Seite zeigt die Punycode-Form, gespeichert wird sie auch so
        var cyr = NewAsk(signIn: false, tweak: q => q["return"] = "https://\u0430pp.example/linked");
        var page = System.Net.WebUtility.HtmlDecode(await Html(await rig.Http.SendAsync(Page(cyr.Url, rig.Cookie), TestContext.Current.CancellationToken)));
        Assert.Contains("https://xn--", page); Assert.Contains("/linked", page);
        Assert.Equal(HttpStatusCode.OK, (await ConfirmAsync(rig, cyr)).Response.StatusCode);
        Assert.StartsWith("https://xn--", await rig.Db.ScalarAsync<string>("select origin from app_links"));

        // derselbe Ursprung, anderer Pfad: ohne Haken wird abgelehnt, nichts verbraucht und nichts geaendert
        var ask = NewAsk(signIn: false);
        Assert.Equal(HttpStatusCode.OK, (await ConfirmAsync(rig, ask)).Response.StatusCode);
        var other = NewAsk(signIn: false, tweak: q => q["return"] = "https://app.example/elsewhere");
        await Fresh(rig, true);  // Verbinden hat die Freigabe verbraucht
        var otherPage = System.Net.WebUtility.HtmlDecode(await Html(await rig.Http.SendAsync(Page(other.Url, rig.Cookie), TestContext.Current.CancellationToken)));
        Assert.Contains("replace_return", otherPage);
        var keyBefore = await rig.Db.ScalarAsync<string>("select encode(key_hash, 'hex') from ai_apps where name = 'Calendar'");
        var (refused, body) = await ConfirmAsync(rig, other);
        Assert.Equal(HttpStatusCode.Conflict, refused.StatusCode);
        Assert.Equal(keyBefore, await rig.Db.ScalarAsync<string>("select encode(key_hash, 'hex') from ai_apps where name = 'Calendar'"));
        Assert.Equal("https://app.example/linked", await rig.Db.ScalarAsync<string>("select return_uri from app_links where origin = 'https://app.example'"));
        var (ok, _) = await ConfirmAsync(rig, other, new { replaceReturn = true });
        Assert.Equal(HttpStatusCode.OK, ok.StatusCode);
        Assert.Equal("https://app.example/elsewhere", await rig.Db.ScalarAsync<string>("select return_uri from app_links where origin = 'https://app.example'"));
    }

    [Fact]
    public async Task A_replayed_code_revokes_only_with_proof_and_a_reconnect_removes_every_old_code()
    {
        await using var rig = await Start();
        var ask = NewAsk();
        var (code, t) = await LinkAsync(rig, ask);
        var key = t.GetProperty("key").GetString()!;
        // wer nur den Code kennt (falscher Verifier oder falsche Adresse), widerruft nichts
        Assert.Equal(HttpStatusCode.BadRequest, (await Exchange(rig, code, OidcRig.NewVerifier())).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await Exchange(rig, code, ask.Verifier, "https://app.example/other")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, await Probe(rig, key));   // der Schluessel gilt noch

        // erneut verbinden: alle alten Codes sind weg, auch der eingeloeste; mit Beweis vorgelegt, ruehrt er die neuen Schluessel nicht an
        var (_, second) = await LinkAsync(rig, NewAsk(tweak: q => q["newKey"] = "1"));
        var newKey = second.GetProperty("key").GetString()!;
        Assert.Equal(0L, await rig.Db.ScalarAsync<long>("select count(*) from app_link_codes where hash = $1", OidcRules.Hash(code)));
        Assert.Equal(HttpStatusCode.BadRequest, (await Exchange(rig, code, ask.Verifier)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, await Probe(rig, newKey));
    }

    [Fact]
    public async Task Connecting_always_uses_up_the_second_factor_and_the_cheap_checks_come_first()
    {
        await using var rig = await Start();
        // ein Zeitfenster (nicht "einmal") wird trotzdem verbraucht
        var ask = NewAsk();
        var (res, _) = await ConfirmAsync(rig, ask);
        Assert.Equal(HttpStatusCode.OK, res.StatusCode);
        Assert.Equal(0L, await rig.Db.ScalarAsync<long>("select count(*) from sessions where step_up_until is not null"));
        // ohne ein Recht (weder KI noch Anmelden) wird abgelehnt, ohne die Freigabe anzutasten
        var none = NewAsk(name: "Leer", tweak: q => { q["return"] = "https://third.example/linked"; q["signin_redirect"] = "https://third.example/cb"; q["signin_post_logout"] = null; q["signin_backchannel_logout"] = null; });
        await Fresh(rig, true);
        var page = await Html(await rig.Http.SendAsync(Page(none.Url, rig.Cookie), TestContext.Current.CancellationToken));
        var q = System.Web.HttpUtility.ParseQueryString(none.Url[(none.Url.IndexOf('?') + 1)..]);
        var post = await rig.Http.SendAsync(Req(HttpMethod.Post, "/connect", rig.Cookie, new Dictionary<string, object?> { ["action"] = "link", ["form_token"] = FormToken(page), ["app"] = "Leer", ["return"] = q["return"], ["want"] = q["want"], ["state"] = q["state"], ["code_challenge"] = q["code_challenge"], ["code_challenge_method"] = "S256", ["signin_redirect"] = q["signin_redirect"], ["signin_roles"] = q["signin_roles"], ["ai"] = false, ["signIn"] = false }), TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.BadRequest, post.StatusCode);
        Assert.Equal(1L, await rig.Db.ScalarAsync<long>("select count(*) from sessions where step_up_until is not null"));       // die Freigabe ist noch da
    }

    [Fact]
    public async Task A_code_that_expired_loses_its_encrypted_payload_on_the_next_page_load_or_exchange()
    {
        var time = new ManualTime(DateTimeOffset.UtcNow);
        await using var rig = await Start(time);
        var ask = NewAsk();
        await ConfirmAsync(rig, ask);
        Assert.Equal(1L, await rig.Db.ScalarAsync<long>("select count(*) from app_link_codes where payload is not null"));
        time.Advance(TimeSpan.FromSeconds(61));
        await rig.Http.SendAsync(Page(NewAsk().Url, rig.Cookie), TestContext.Current.CancellationToken);                        // Seite laden raeumt auf
        Assert.Equal(0L, await rig.Db.ScalarAsync<long>("select count(*) from app_link_codes where payload is not null"));
        Assert.Equal(1L, await rig.Db.ScalarAsync<long>("select count(*) from app_link_codes"));                                  // die Zeile bleibt kurz (Erkennen einer zweiten Vorlage), ohne Schluessel
        time.Advance(TimeSpan.FromMinutes(11));
        await Exchange(rig, "x", "y" + new string('z', 30));                                                                     // ein Austausch raeumt auch auf
        Assert.Equal(0L, await rig.Db.ScalarAsync<long>("select count(*) from app_link_codes"));
    }

    [Fact]
    public async Task A_reconnect_keeps_what_it_does_not_ask_about_so_signing_in_and_tools_can_come_in_two_connects()
    {
        // statements is the AI app's key only (docs/TOOL-STATEMENTS.md); it does not matter here
        static string[] ScopesOf(JsonElement t) => [.. t.GetProperty("scopes").EnumerateArray().Select(e => e.GetString()!).Where(x => x != "statements")];
        // the base's two forms ("the centre" asks for signin, "another app" asks for tools) are two connects of the same app (end-to-end run, 2026-12-03)
        await using var rig = await Start();
        var (_, first) = await LinkAsync(rig, NewAsk(signIn: true, tweak: q => q["want"] = "signin"), new { tools = false });
        Assert.NotNull(first.GetProperty("signin").GetProperty("clientSecret").GetString());
        await Fresh(rig, true);
        var (_, second) = await LinkAsync(rig, NewAsk(signIn: false, tweak: q => q["want"] = "tools"), new { signIn = false });
        Assert.Equal(["signin", "tools"], ScopesOf(second));
        Assert.Equal(1L, await rig.Db.ScalarAsync<long>("select count(*) from oidc_apps where enabled"));       // the sign-in entry was not taken away by the tools connect
        Assert.Equal(1L, await rig.Db.ScalarAsync<long>("select count(*) from app_links where oidc_app_id is not null"));
        Assert.Equal(HttpStatusCode.OK, await Probe(rig, second.GetProperty("key").GetString()!));
        // and the other way round: a connect that asks for signin only keeps the tools
        await Fresh(rig, true);
        var (_, third) = await LinkAsync(rig, NewAsk(signIn: true, tweak: q => q["want"] = "signin"), new { tools = false });
        Assert.Equal(["signin", "tools"], ScopesOf(third));
        // since CONTRACT-03 a reconnect never removes a scope: unticking signin on a reconnect keeps it (smaller only with newKey=1 or unlink and connect again)
        await Fresh(rig, true);
        var (_, fourth) = await LinkAsync(rig, NewAsk(signIn: true), new { signIn = false });
        Assert.Equal(["signin", "tools"], ScopesOf(fourth));
        Assert.Equal(1L, await rig.Db.ScalarAsync<long>("select count(*) from oidc_apps where enabled"));
    }

    [Fact]
    public async Task A_reconnect_keeps_the_other_scopes_of_the_key_and_the_state_survives_the_callback_encoded()
    {
        await using var rig = await Start();
        var (_, first) = await LinkAsync(rig, NewAsk(signIn: false));
        var id = await rig.Db.ScalarAsync<Guid>("select id from ai_apps");
        await Fresh(rig, true);  // Verbinden hat die Freigabe verbraucht
        var put = await rig.Http.SendAsync(Req(HttpMethod.Put, $"/api/ai/apps/{id}", rig.Cookie, new { name = "Calendar", allowed = new[] { "openai" }, scopes = new[] { "tools", "bindings" } }), TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.NoContent, put.StatusCode);
        var ask = NewAsk(signIn: true, tweak: q => q["state"] = "ab+cd/ef=gh+ij/kl=mn+op/qr==");
        var (res, body) = await ConfirmAsync(rig, ask);
        Assert.Equal(HttpStatusCode.OK, res.StatusCode);
        Assert.Equal("ab+cd/ef=gh+ij/kl=mn+op/qr==", Location(body)["state"]);
        var ex = await Exchange(rig, Location(body)["code"], ask.Verifier);
        Assert.Equal(["signin", "bindings", "tools"], (await Json(ex)).GetProperty("scopes").EnumerateArray().Select(e => e.GetString()).ToArray());
    }

    [Fact]
    public async Task A_reconnect_that_fails_halfway_is_rolled_back_and_unlinking_works_for_a_blocked_app()
    {
        await using var rig = await Start();
        var (_, first) = await LinkAsync(rig, NewAsk());
        var key = first.GetProperty("key").GetString()!;
        var secret = first.GetProperty("signin").GetProperty("clientSecret").GetString()!;
        // ein Fehler ganz am Ende (der Code kann nicht gespeichert werden): alles davor wird zurueckgenommen
        await rig.Db.ExecAsync("create function link_fail() returns trigger language plpgsql as $$ begin raise exception 'boom'; end $$");
        await rig.Db.ExecAsync("create trigger link_fail before insert on app_link_codes for each row execute function link_fail()");
        try { await ConfirmAsync(rig, NewAsk()); } catch (Exception) { /* der Test-Server reicht den Fehler weiter */ }
        await rig.Db.ExecAsync("drop trigger link_fail on app_link_codes");
        Assert.Equal(HttpStatusCode.OK, await Probe(rig, key));      // der alte Schluessel gilt noch
        Assert.Equal(OidcRules.Hash(secret), await rig.Db.ScalarAsync<string>("select secret_hash from oidc_apps"));
        Assert.True(await rig.Db.ScalarAsync<bool>("select enabled from oidc_apps"));
        Assert.Equal(1L, await rig.Db.ScalarAsync<long>("select count(*) from ai_apps")); Assert.Equal(1L, await rig.Db.ScalarAsync<long>("select count(*) from oidc_apps"));

        // eine gesperrte App kann sich trotzdem trennen (das nimmt nur Macht weg)
        var id = await rig.Db.ScalarAsync<Guid>("select id from ai_apps");
        await Fresh(rig, true);  // Verbinden hat die Freigabe verbraucht
        Assert.Equal(HttpStatusCode.NoContent, (await rig.Http.SendAsync(Req(HttpMethod.Put, $"/api/ai/apps/{id}/active", rig.Cookie, new { active = false }), TestContext.Current.CancellationToken)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, await Probe(rig, key));       // die KI-API sagt app_disabled
        Assert.Equal(HttpStatusCode.NoContent, (await rig.Http.SendAsync(Bearer(HttpMethod.Delete, "/api/connect/me", key), TestContext.Current.CancellationToken)).StatusCode);
        Assert.False(await rig.Db.ScalarAsync<bool>("select enabled from oidc_apps"));
    }
}

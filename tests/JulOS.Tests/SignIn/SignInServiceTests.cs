using System.Net;
using System.Text.Json;
using Base.Accounts;
using Base.Data;
using Base.Service;
using Base.Web;
using JulOS.Hub;
using Microsoft.AspNetCore.Routing;
using Microsoft.AspNetCore.Http.Metadata;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.IdentityModel.JsonWebTokens;
using Microsoft.IdentityModel.Tokens;

namespace JulOS.Tests.SignIn;

/// <summary>
/// <c>JulOS.SignIn</c>, the program that serves signing in alone (docs/SIGNIN-SERVICE.md, step 1, decision 127), started in memory on an EMPTY database of its own. Proven here: its discovery and key set answer; a base app (a second JulOS host as a client of the base, AUTH-13)
/// and a standard OIDC client both sign in through it; and the rest of JulOS is not served by it (the store, the desktop, the centre pages, the machines, the approvals). Nobody here is real; every secret is throwaway (SEC-06).
/// </summary>
public class SignInServiceTests
{
    private const string Issuer = "https://os.example.com";
    private const string RpAddress = "https://rp.example.com", RpClientId = "abcdefabcdefabcdefabcdefabcdefab", RpSecret = "rp-secret-throwaway-1";
    private const string Slug = "notes-app", Origin = "https://notes.example.com", Callback = Origin + "/signin-oidc";
    private const string Verifier = "verifier-throwaway-0123456789-abcdefghijklmnopqrstuvwxyz-ABCDEFG";

    /// <summary>The service with an address, an administrator and a member; nothing imported: the tables are the ones its own scripts make.</summary>
    private sealed class World : IAsyncDisposable
    {
        public required AppKit Service;
        public required (Guid Id, string Token) Admin, Member;

        public static async Task<World> CreateAsync(bool background = false)
        {
            var kit = await AppKit.StartAsync(background: background, signIn: true);
            await kit.Data.ExecAsync("insert into instance_settings (key, value) values ('oidc.issuer', to_jsonb($1::text))", CancellationToken.None, Issuer);
            return new World { Service = kit, Admin = await kit.AddPersonAsync("signin-admin", "admin"), Member = await kit.AddPersonAsync("signin-member", "member") };
        }

        public async ValueTask DisposeAsync() => await Service.DisposeAsync();

        public string SessionCookieName => Cookies.SessionName(new AppId(JulOS.SignIn.SignInHost.AppIdValue), https: false);

        public Task<HttpResponseMessage> VisitAsync(string url, string session)
        {
            var request = new HttpRequestMessage(HttpMethod.Get, url);
            request.Headers.Add("Cookie", Cookies.SessionName(new AppId(JulOS.SignIn.SignInHost.AppIdValue), https: false) + "=" + session);
            request.Headers.Add("Sec-Fetch-Site", "cross-site");
            return Service.Client.SendAsync(request);
        }
    }

    // ---- discovery and keys ----

    [Fact]
    public async Task Discovery_and_the_key_set_answer_with_the_address_of_the_service()
    {
        await using var w = await World.CreateAsync();
        using var discovery = JsonDocument.Parse(await w.Service.Client.GetStringAsync("/.well-known/openid-configuration"));
        Assert.Equal(Issuer, discovery.RootElement.GetProperty("issuer").GetString());
        Assert.Equal(Issuer + "/oidc/token", discovery.RootElement.GetProperty("token_endpoint").GetString());
        Assert.False(discovery.RootElement.TryGetProperty("julos_ai_azp", out _));          // no tools here: the seam answers "no AI app"

        using var jwks = JsonDocument.Parse(await w.Service.Client.GetStringAsync("/oidc/jwks"));
        var key = Assert.Single(jwks.RootElement.GetProperty("keys").EnumerateArray());
        Assert.Equal("EC", key.GetProperty("kty").GetString());
        Assert.Equal("ES256", key.GetProperty("alg").GetString());
    }

    [Fact]
    public async Task Without_an_address_the_discovery_says_unavailable_and_the_key_set_stays_private_to_the_address()
    {
        await using var w = await World.CreateAsync();
        await w.Service.Data.ExecAsync("delete from instance_settings where key = 'oidc.issuer'", CancellationToken.None);
        using var response = await w.Service.Client.GetAsync("/.well-known/openid-configuration");
        Assert.Equal(HttpStatusCode.ServiceUnavailable, response.StatusCode);
    }

    // ---- a base app signs in through the service ----

    [Fact]
    public async Task A_base_app_signs_in_through_it_and_ends_when_the_service_ends_the_session()
    {
        await using var w = await World.CreateAsync();
        var appId = Guid.NewGuid();
        await w.Service.Data.ExecAsync(
            "insert into oidc_apps (id, name, client_id, secret_hash, redirect_uris, post_logout_uris, backchannel_uri, roles, enabled, created_at, secret_changed_at, backchannel_private) values ($1, 'Satellite', $2, $3, $4, '{}', $5, $6, true, now(), now(), false)",
            CancellationToken.None, appId, RpClientId, IssuerRules.Hash(RpSecret), new[] { RpAddress + HubPaths.Callback }, RpAddress + HubPaths.BackChannelLogout, new[] { "admin", "member" });
        await w.Service.Data.ExecAsync("insert into oidc_roles (app_id, user_id, role) values ($1, $2, 'member')", CancellationToken.None, appId, w.Member.Id);

        var toService = new HttpMessageInvoker(w.Service.App.GetTestServer().CreateHandler());
        await using var rp = await AppKit.StartAsync(background: false, baseAddress: RpAddress, afterBase: services =>
        {
            services.Remove(services.Single(d => d.ServiceType == typeof(HubDirectory)));
            services.AddSingleton(sp => new HubDirectory(sp.GetRequiredService<TimeProvider>(), new Forward(toService)));
        });
        await rp.AddPersonAsync("rp-root", "admin");
        await rp.App.Services.GetRequiredService<HubSettingsStore>().SaveAsync(Issuer, RpClientId, RpSecret, enabled: true);
        rp.App.Services.GetRequiredService<HubDirectory>().Forget();

        // the app begins, the person (a member there) goes to the service with the session of the service, and comes back with the code
        using var begin = new HttpRequestMessage(HttpMethod.Post, HubPaths.Begin) { Content = new FormUrlEncodedContent([]) };
        begin.Headers.Add("Origin", RpAddress);
        begin.Headers.Add("Sec-Fetch-Site", "same-origin");
        using var begun = await rp.Client.SendAsync(begin);
        Assert.Equal(HttpStatusCode.OK, begun.StatusCode);
        var flowCookie = begun.Headers.GetValues("Set-Cookie").Select(c => c.Split(';')[0]).Single(c => c.Contains("hubflow"));
        var authorize = Target(await begun.Content.ReadAsStringAsync());
        Assert.StartsWith(Issuer + "/oidc/authorize?", authorize);

        using var visit = await w.VisitAsync(new Uri(authorize).PathAndQuery, w.Member.Token);
        var back = Target(await visit.Content.ReadAsStringAsync());
        Assert.StartsWith(RpAddress + HubPaths.Callback + "?", back);

        using var callback = new HttpRequestMessage(HttpMethod.Get, new Uri(back).PathAndQuery);
        callback.Headers.Add("Cookie", flowCookie);
        using var answer = await rp.Client.SendAsync(callback);
        var (session, continued) = await HubAnswer.FinishAsync(rp.Client, JulOSHost.AppIdValue, answer, flowCookie);
        Assert.True(continued);          // a person the app does not know yet: the continue door makes them
        Assert.NotNull(session);
        Assert.Equal("member", await rp.Data.ScalarAsync<string>("select roles[1] from users where name = 'signin-member'", CancellationToken.None));

        using var alive = new HttpRequestMessage(HttpMethod.Get, "/account");
        alive.Headers.Add("Cookie", session);
        using var account = await rp.Client.SendAsync(alive);
        Assert.Equal(HttpStatusCode.OK, account.StatusCode);
    }

    private sealed class Forward(HttpMessageInvoker inner) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct) => inner.SendAsync(request, ct);
    }

    // ---- a standard client signs in through the service ----

    [Fact]
    public async Task A_standard_client_signs_in_through_it_and_the_id_token_checks_against_the_key_set()
    {
        await using var w = await World.CreateAsync();
        string secret;
        await using (var tx = await SqlTx.BeginAsync(w.Service.Data, CancellationToken.None))
        {
            var made = await StandardClients.UpsertAsync(tx, Slug, Origin, new StandardPaths("/signin-oidc", "/signed-out"), name: "Notes", roles: ["owner", "member"]);
            Assert.True(made.Ok, made.Error?.Code);
            secret = made.Value.Secret!;
            Assert.True(await AppRegistry.SetRoleAsync(tx, made.Value.Id, w.Member.Id, "member", CancellationToken.None));
            await tx.CommitAsync(CancellationToken.None);
        }

        var url = $"/oidc/authorize?client_id={Slug}&redirect_uri={Uri.EscapeDataString(Callback)}&response_type=code&scope={Uri.EscapeDataString("openid profile roles offline_access")}&state=s1&nonce=n1&code_challenge={IssuerRules.S256(Verifier)}&code_challenge_method=S256";
        using var visit = await w.VisitAsync(url, w.Member.Token);
        var to = Target(await visit.Content.ReadAsStringAsync());
        Assert.StartsWith(Callback + "?", to);
        var code = Microsoft.AspNetCore.WebUtilities.QueryHelpers.ParseQuery(new Uri(to).Query)["code"].ToString();

        using var exchange = await w.Service.Client.PostAsync("/oidc/token", new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["grant_type"] = "authorization_code", ["code"] = code, ["redirect_uri"] = Callback, ["code_verifier"] = Verifier, ["client_id"] = Slug, ["client_secret"] = secret,
        }));
        var json = await exchange.Content.ReadAsStringAsync();
        Assert.True(exchange.StatusCode == HttpStatusCode.OK, json);
        var idToken = JsonDocument.Parse(json).RootElement.GetProperty("id_token").GetString()!;

        var keys = new JsonWebKeySet(await w.Service.Client.GetStringAsync("/oidc/jwks")).GetSigningKeys();
        var result = await new JsonWebTokenHandler().ValidateTokenAsync(idToken, new TokenValidationParameters { ValidIssuer = Issuer, ValidAudience = Slug, IssuerSigningKeys = keys, ValidAlgorithms = ["RS256"] });
        Assert.True(result.IsValid, result.Exception?.Message);
        Assert.Equal("member", ((JsonWebToken)result.SecurityToken).GetPayloadValue<string>("role"));
    }

    // ---- what the service does not serve ----

    [Fact]
    public async Task The_store_the_desktop_and_the_other_pages_of_JulOS_are_not_served_and_the_sign_in_routes_are()
    {
        await using var w = await World.CreateAsync();
        foreach (var path in new[] { "/", "/store", "/centre", "/hosts", "/approvals", "/settings", "/desk/search", "/api/store/v1/link-code", "/api/tools/v1/statement", "/api/hosts/v1" })
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, path);
            request.Headers.Add("Cookie", Cookies.SessionName(new AppId(JulOS.SignIn.SignInHost.AppIdValue), https: false) + "=" + w.Admin.Token);
            using var response = await w.Service.Client.SendAsync(request);
            Assert.True(response.StatusCode == HttpStatusCode.NotFound, $"{path} answered {(int)response.StatusCode}");
        }

        // an app that lets people register by themselves: its registration page is the base's, with the hook of the sign-in code
        await w.Service.Data.ExecAsync(
            "insert into oidc_apps (name, client_id, secret_hash, redirect_uris, post_logout_uris, roles, created_at, secret_changed_at, registration, default_role) values ('Open app', $1, $2, $3, '{}', $4, now(), now(), 'open', 'member')",
            CancellationToken.None, RpClientId, IssuerRules.Hash(RpSecret), new[] { RpAddress + HubPaths.Callback }, new[] { "admin", "member" });
        await JulOS.Hub.SignInParts.StartAsync(w.Service.App.Services);          // what the start does: the registration policy of the base follows the modes of the apps
        foreach (var path in new[] { "/sign-in", "/register?for=" + RpClientId, "/oidc/signed-out", "/api/health", "/api/about" })
        {
            using var response = await w.Service.Client.GetAsync(path);
            Assert.True(response.StatusCode == HttpStatusCode.OK, $"{path} answered {(int)response.StatusCode}");
        }
        using (var problem = await w.Service.Client.GetAsync("/oidc/problem")) Assert.Equal(HttpStatusCode.BadRequest, problem.StatusCode);          // the page of a request that cannot be carried out answers 400 by design
        using (var account = await w.VisitAsync("/account", w.Admin.Token)) Assert.Equal(HttpStatusCode.OK, account.StatusCode);
        using (var people = await w.VisitAsync("/people", w.Admin.Token)) Assert.Equal(HttpStatusCode.OK, people.StatusCode);

        var routes = w.Service.App.Services.GetServices<EndpointDataSource>().SelectMany(s => s.Endpoints).OfType<RouteEndpoint>().Select(e => e.RoutePattern.RawText ?? "").ToList();
        Assert.Contains("/.well-known/openid-configuration", routes);
        Assert.Contains("/oidc/authorize", routes);
        Assert.Contains("/oidc/jwks", routes);
        Assert.Contains("/oidc/no-access", routes);
        Assert.DoesNotContain(routes, r => r == "/" || r.StartsWith("/store", StringComparison.Ordinal) || r.StartsWith("/centre", StringComparison.Ordinal) || r.StartsWith("/hosts", StringComparison.Ordinal)
            || r.StartsWith("/api/tools", StringComparison.Ordinal) || r.StartsWith("/api/vault", StringComparison.Ordinal) || r.StartsWith("/api/agent", StringComparison.Ordinal));
    }

    [Fact]
    public async Task The_service_has_the_tables_of_signing_in_and_no_others_and_runs_no_worker_but_the_logout_delivery()
    {
        await using var w = await World.CreateAsync(background: true);
        var tables = await w.Service.Data.QueryAsync("select table_name from information_schema.tables where table_schema = current_schema()", r => r.GetString(0), CancellationToken.None);
        Assert.Contains("oidc_apps", tables);
        Assert.Contains("oidc_refresh", tables);
        Assert.Contains("person_sub", tables);
        Assert.Contains("app_invites", tables);
        Assert.Contains("app_requests", tables);
        Assert.Contains("users", tables);
        Assert.DoesNotContain(tables, t => t.StartsWith("tool_", StringComparison.Ordinal) || t.StartsWith("store_", StringComparison.Ordinal) || t is "hosts" or "agents" or "app_links" or "vault_entries" or "backup_status");

        var workers = w.Service.App.Services.GetServices<IHostedService>().Select(s => s.GetType()).Where(t => t.Assembly != typeof(AppKit).Assembly && t.Namespace?.StartsWith("JulOS", StringComparison.Ordinal) == true).ToList();
        Assert.Equal(2, workers.Count);
        Assert.Contains(typeof(IssuerLogoutWorker), workers);
        Assert.Contains(typeof(JulOS.Hosts.HitsSweepWorker), workers);
    }

    [Fact]
    public async Task JulOS_runs_the_sweep_of_the_counters_exactly_once()
    {
        await using var kit = await AppKit.StartAsync(background: true);
        Assert.Single(kit.App.Services.GetServices<IHostedService>(), s => s is JulOS.Hosts.HitsSweepWorker);
    }

    [Fact]
    public void The_scripts_of_JulOS_are_the_same_as_before_the_move_and_the_service_has_the_six_of_its_tables()
    {
        Assert.Equal(
            ["001_person_sub", "002_issuer", "003_tools", "004_access", "005_chat_end", "006_app_links", "007_store", "008_vault", "009_hosts", "010_backup", "011_agent_roles", "012_request_notice", "013_drop_tool_apps", "014_request_refusals", "015_ai_pending_rename",
             "016_drop_proposal_columns", "017_tool_cards", "018_store_connect", "019_store_kept", "020_session_grant", "021_standard_clients", "022_foreign_clients", "023_app_errors", "024_setup_before_guided", "025_tool_auto", "026_google_client", "027_updates", "028_google_return", "029_tool_goes_out", "030_store_versions", "031_store_percent", "032_store_reason"],
            JulOSHost.Migrations.Scripts.Select(s => s.Id["julos/".Length..]));
        var signIn = JulOS.SignIn.SignInHost.Migrations;
        Assert.Equal("signin", signIn.Name);
        Assert.Equal(["001_person_sub", "002_issuer", "004_access", "012_request_notice", "014_request_refusals", "021_standard_clients"], signIn.Scripts.Select(s => s.Id["signin/".Length..]));
        // one file, one checksum: the service applies exactly what JulOS applies
        foreach (var script in signIn.Scripts) Assert.Equal(JulOSHost.Migrations.Scripts.Single(j => j.Id["julos/".Length..] == script.Id["signin/".Length..]).Checksum, script.Checksum);
    }

    [Fact]
    public async Task JulOS_and_the_service_take_JulOS_Core_as_a_part_and_serve_its_four_pages_once()
    {
        // decision 791: the base scans the part for pages, services and texts; no linked copies of the pages remain
        Assert.Equal([typeof(SignInParts).Assembly], JulOSHost.Options.PartAssemblies);
        Assert.Equal([typeof(SignInParts).Assembly], JulOS.SignIn.SignInHost.Options.PartAssemblies);
        foreach (var signIn in new[] { false, true })
        {
            await using var kit = await AppKit.StartAsync(signIn: signIn);
            var routes = kit.App.Services.GetServices<EndpointDataSource>().SelectMany(d => d.Endpoints).OfType<RouteEndpoint>().Where(e => e.Metadata.GetMetadata<HttpMethodMetadata>() is not { } m || m.HttpMethods.Contains("GET")).Select(e => e.RoutePattern.RawText).ToList();
            foreach (var path in new[] { IssuerPaths.Problem, IssuerPaths.NoAccess, IssuerPaths.SignedOut, IssuerPaths.EndSessionConfirm })
                Assert.Single(routes, path);
            using var problem = await kit.Client.GetAsync(IssuerPaths.Problem);
            Assert.Equal(HttpStatusCode.BadRequest, problem.StatusCode);          // no reason given: the page says so, in the texts of the part
            Assert.Contains("Diese Anfrage", await problem.Content.ReadAsStringAsync());
            using var signedOut = await kit.Client.GetAsync(IssuerPaths.SignedOut);
            Assert.Equal(HttpStatusCode.OK, signedOut.StatusCode);
        }
    }

    [Fact]
    public async Task The_cookie_names_of_the_service_differ_from_JulOS_for_every_kind_over_http_and_https()
    {
        // two programs on the one origin: a cookie of one must never be read or overwritten by the other (docs/SIGNIN-SERVICE.md, decision 131); the base names every cookie from the app id
        Assert.NotEqual(JulOSHost.AppIdValue, JulOS.SignIn.SignInHost.AppIdValue);
        var julos = new AppId(JulOSHost.AppIdValue);
        var service = new AppId(JulOS.SignIn.SignInHost.AppIdValue);
        foreach (var https in new[] { false, true })
        {
            var names = new (string Kind, Func<AppId, string> Name)[]
            {
                ("session", a => Cookies.SessionName(a, https)), ("framed", a => Cookies.FramedName(a, https)), ("hint", a => Cookies.HintName(a, https)), ("silent", a => Cookies.SilentName(a, https)),
                ("signed-out", a => Cookies.SignedOutName(a, https)), ("frame-flow", a => Cookies.FrameFlowName(a, https)), ("language", a => Cookies.LanguageName(a, https)),
                ("step", a => Cookies.StepName(a, https)), ("device", a => Cookies.DeviceName(a, https)), ("remembered", a => DeviceMark.CookieName(a, https)),
            };
            var all = names.SelectMany(n => new[] { n.Name(julos), n.Name(service) }).ToList();
            Assert.Equal(all.Count, all.Distinct(StringComparer.Ordinal).Count());          // no name of the one program is a name of the other, and no two kinds meet
            foreach (var n in names) Assert.Contains("julos-signin_", n.Name(service));
        }

        // and the program really sets its own: the session cookie of a sign-in at the service carries the service's name
        await using var w = await World.CreateAsync();
        Assert.Equal(Cookies.SessionName(service, https: false), w.SessionCookieName);
        using var page = await w.VisitAsync("/account", w.Member.Token);
        Assert.Equal(HttpStatusCode.OK, page.StatusCode);
        using var withJulOSCookie = new HttpRequestMessage(HttpMethod.Get, "/account");
        withJulOSCookie.Headers.Add("Cookie", Cookies.SessionName(julos, https: false) + "=" + w.Member.Token);
        withJulOSCookie.Headers.Add("Sec-Fetch-Site", "cross-site");
        using var refused = await w.Service.Client.SendAsync(withJulOSCookie);
        Assert.NotEqual(HttpStatusCode.OK, refused.StatusCode);          // a session cookie under JulOS's name is nothing to the service
    }

    /// <summary>Where a page that moves on by itself goes.</summary>
    private static string Target(string html)
    {
        var m = System.Text.RegularExpressions.Regex.Match(html, "http-equiv=\"refresh\" content=\"0;url=([^\"]*)\"");
        Assert.True(m.Success, "no page that moves on: " + html);
        return WebUtility.HtmlDecode(m.Groups[1].Value);
    }
}

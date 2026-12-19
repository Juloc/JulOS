using System.Net;
using System.Text;
using System.Text.Json;
using Base.Data;
using JulOS.Hub;
using JulOS.Notify;
using JulOS.Store;
using JulOS.Tests.Hub;
using JulOS.Tests.Import;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.IdentityModel.JsonWebTokens;
using Answer = JulOS.Tests.Store.StoreDoorTests.Answer;

namespace JulOS.Tests.Store;

/// <summary>
/// The docker app's door for foreign apps (decision 129): <c>POST</c> and <c>DELETE /api/store/v1/oidc-client</c> make and remove the standard sign-in client of an app of another platform, the notify token it gets, the door
/// <c>POST /api/apps/notify/v1/foreign</c> and the read of the roles the app declares. The docker app is the stand-in of the store, the sign-in is a real one on the imported made-up install; every address, key and secret is
/// made up (SEC-06).
/// </summary>
public class ForeignClientTests
{
    private const string Door = StorePaths.OidcClient, Wiki = "wiki", WikiOrigin = "https://wiki.example.com", Callback = WikiOrigin + "/signin-oidc";

    /// <summary>The store's host with a catalog that has a foreign app (<c>wiki</c>), a base app (<c>todo</c>) and a key of the docker app.</summary>
    private sealed class Foreign : IAsyncDisposable
    {
        public StoreHost Host = null!;
        public string Key = "";

        public static async Task<Foreign> StartAsync()
        {
            var f = new Foreign { Host = await StoreHost.StartAsync() };
            f.Host.Docker.Catalog.Add((Wiki, "Wiki", "2.0.0", false, "home", 0, null));
            f.Host.Docker.Extras[Wiki] = new() { ["foreign"] = true };
            f.Host.Docker.Catalog.Add(("board", "Board", "1.0.0", false, "home", 0, null));
            f.Host.Docker.Extras["board"] = new() { ["foreign"] = "yes" };          // only the JSON true counts
            f.Key = await StoreDoorTests.KeyAsync(f.Host);
            return f;
        }

        public Task<Answer> PostAsync(string body, string? key = null, string app = Wiki) => StoreDoorTests.SendAsync(Host, HttpMethod.Post, Door, body, key ?? Key);

        public Task<Answer> RegisterAsync(string app = Wiki, string origin = WikiOrigin, string? extra = null, string? key = null) =>
            StoreDoorTests.SendAsync(Host, HttpMethod.Post, Door, $"{{\"app\":\"{app}\",\"origin\":\"{origin}\"{extra}}}", key ?? Key);

        public Task<Answer> RemoveAsync(string app = Wiki, string? key = null) => StoreDoorTests.SendAsync(Host, HttpMethod.Delete, Door + "?app=" + app, null, key ?? Key);

        public Task<long> CountAsync(string sql, params object[] args) => Host.Links.CountAsync(sql, args);
        public IssuerHost Centre => Host.Links.Centre;
        public IServiceProvider Services => Centre.Kit.App.Services;

        public ValueTask DisposeAsync() => Host.DisposeAsync();
    }

    private static string Str(Answer a, string name) => a.Json.GetProperty(name).GetString()!;

    // ---- the door: who comes in and what is refused ----

    [Fact]
    public async Task The_door_refuses_a_key_without_install_no_key_and_a_wrong_key_and_makes_nothing()
    {
        await using var f = await Foreign.StartAsync();
        foreach (var key in new string?[] { await StoreDoorTests.KeyAsync(f.Host, "https://other.example.com", "tools"), await StoreDoorTests.KeyAsync(f.Host, "https://elsewhere.example.com", "install"), "cak_not-a-key-of-anybody" })
        {
            var no = await f.RegisterAsync(key: key);
            Assert.Equal((HttpStatusCode.Unauthorized, "unauthorized"), (no.Status, no.ErrorCode));
            Assert.Equal(HttpStatusCode.Unauthorized, (await f.RemoveAsync(key: key)).Status);
        }
        Assert.Equal(HttpStatusCode.Unauthorized, (await StoreDoorTests.SendAsync(f.Host, HttpMethod.Post, Door, "{\"app\":\"wiki\",\"origin\":\"" + WikiOrigin + "\"}", null)).Status);
        Assert.Equal(0, await f.CountAsync("select count(*) from foreign_clients"));
        Assert.Equal(0, await f.CountAsync("select count(*) from oidc_apps where kind = 'standard'"));
    }

    [Fact]
    public async Task A_base_app_an_app_without_the_flag_and_an_app_the_catalog_does_not_have_are_refused_and_so_are_wrong_bodies()
    {
        await using var f = await Foreign.StartAsync();
        var baseApp = await f.RegisterAsync("todo", "https://todo.example.com");          // a base app of the catalog: link-code is its door
        Assert.Equal((HttpStatusCode.Conflict, "not_foreign"), (baseApp.Status, baseApp.ErrorCode));
        Assert.Equal("not_foreign", (await f.RegisterAsync("board", "https://board.example.com")).ErrorCode);          // "foreign": "yes" is no true
        var unknown = await f.RegisterAsync("nothing-like-it", "https://nothing.example.com");
        Assert.Equal((HttpStatusCode.NotFound, "not_in_catalog"), (unknown.Status, unknown.ErrorCode));
        Assert.Equal("bad_request", (await f.RegisterAsync("Not An App")).ErrorCode);
        Assert.Equal("bad_request", (await f.RegisterAsync("x")).ErrorCode);                      // a client id is 2 to 40
        Assert.Equal("bad_request", (await f.PostAsync("[1]")).ErrorCode);
        Assert.Equal("bad_request", (await f.PostAsync("not json")).ErrorCode);
        Assert.Equal("bad_request", (await f.RegisterAsync(extra: ",\"callback\":5")).ErrorCode);
        Assert.Equal("bad_request", (await f.RegisterAsync(extra: ",\"callback\":\"\"")).ErrorCode);          // a client needs a way back
        Assert.Equal("bad_request", (await f.RegisterAsync(extra: ",\"signedOut\":\"no-slash\"")).ErrorCode);
        Assert.Equal("bad_request", (await f.RegisterAsync(extra: ",\"backchannel\":\"//other.example.com/x\"")).ErrorCode);
        Assert.Equal(HttpStatusCode.RequestEntityTooLarge, (await f.RegisterAsync(extra: ",\"callback\":\"/" + new string('x', StorePaths.BodyCap) + "\"")).Status);
        Assert.Equal(0, await f.CountAsync("select count(*) from foreign_clients"));
        Assert.Equal(1, await f.CountAsync("select count(*) from account_audit where event = 'store.door.client' and detail like '%refused=not_foreign%' and detail like '%app=todo%'"));
    }

    [Fact]
    public async Task An_origin_that_is_not_https_not_a_full_host_not_under_the_docker_apps_parent_or_JulOSs_own_is_refused()
    {
        await using var f = await Foreign.StartAsync();
        foreach (var origin in new[] { "http://wiki.example.com", "https://wiki.example.com:8443", "https://wiki.example.com/path", "https://wiki", "wiki.example.com", "https://user@wiki.example.com", "https://WIKI.example.net", "https://wiki.example.net", "https://example.com", "https://docker.example.org" })
        {
            var no = await f.RegisterAsync(origin: origin);
            Assert.True(no.ErrorCode is "bad_origin", origin + " -> " + no.Raw);
        }
        // JulOS's own address (the centre's), the docker app's own and the site's
        foreach (var own in new[] { OldInstall.IssuerAddress, StoreHost.DockerOrigin })
        {
            var no = await f.RegisterAsync(origin: own);
            Assert.Equal((HttpStatusCode.Conflict, "own_origin"), (no.Status, no.ErrorCode));
        }
        await f.Centre.Data.ExecAsync("insert into instance_settings (key, value) values ('site.address', to_jsonb($1::text)) on conflict (key) do update set value = excluded.value", CancellationToken.None, "https://site.example.com");
        Assert.Equal("own_origin", (await f.RegisterAsync(origin: "https://site.example.com")).ErrorCode);
        Assert.Equal(0, await f.CountAsync("select count(*) from foreign_clients"));
        Assert.Equal(1, await f.CountAsync("select count(*) from account_audit where event = 'store.door.client' and detail like '%refused=own_origin%' and detail like '%site.example.com%'"));
    }

    [Fact]
    public async Task The_parent_is_the_docker_host_minus_one_label_with_two_labels_left_and_no_registry_suffix()
    {
        Assert.Equal("example.com", StoreRules.ParentOf("docker.example.com"));
        Assert.Equal("example.co.uk", StoreRules.ParentOf("docker.example.co.uk"));
        Assert.Equal("docker.example.com", StoreRules.ParentOf("a.docker.example.com"));          // exactly one label goes
        Assert.Equal("local", StoreRules.ParentOf("docker.local"));
        foreach (var none in new[] { "docker.co.uk", "docker.com.au", "docker.com", "docker.org", "example.com", "docker", "docker.example", null })
            Assert.Null(StoreRules.ParentOf(none));
        Assert.True(StoreRules.UnderParent("wiki.example.com", "docker.example.com"));
        Assert.True(StoreRules.UnderParent("wiki.team.example.com", "docker.example.com"));
        Assert.False(StoreRules.UnderParent("example.com", "docker.example.com"));
        Assert.False(StoreRules.UnderParent("wiki.co.uk", "docker.co.uk"));

        // at the door: a docker app at docker.co.uk has no parent, so nothing is registered under it
        await using var f = await Foreign.StartAsync();
        await f.Centre.Data.ExecAsync("update instance_settings set value = to_jsonb($1::text) where key = 'store.dockerapp_origin'", CancellationToken.None, "https://docker.co.uk");
        var key = await StoreDoorTests.KeyAsync(f.Host, "https://docker.co.uk");
        var no = await f.RegisterAsync(origin: "https://wiki.co.uk", key: key);
        Assert.Equal((HttpStatusCode.BadRequest, "bad_origin"), (no.Status, no.ErrorCode));
        Assert.Equal(0, await f.CountAsync("select count(*) from foreign_clients"));
    }

    [Fact]
    public async Task An_origin_that_a_live_link_another_foreign_app_or_another_client_uses_is_taken_and_a_client_of_another_way_with_the_id_is_taken_too()
    {
        await using var f = await Foreign.StartAsync();
        // a live link of a base app
        await StoreDoorTests.KeyAsync(f.Host, "https://linked.example.com", "tools");
        var link = await f.RegisterAsync(origin: "https://linked.example.com");
        Assert.Equal((HttpStatusCode.Conflict, "taken_origin"), (link.Status, link.ErrorCode));
        // the sign-in address of a base app of the centre (the made-up app of the imported install lives at its own origin)
        var appOrigin = new Uri(OldInstall.AppReturn).GetLeftPart(UriPartial.Authority);
        Assert.Equal("taken_origin", (await f.RegisterAsync(origin: appOrigin)).ErrorCode);
        // another foreign app
        Assert.Equal(HttpStatusCode.OK, (await f.RegisterAsync()).Status);
        f.Host.Docker.Catalog.Add(("wiki2", "Wiki Two", "1.0.0", false, "home", 0, null));
        f.Host.Docker.Extras["wiki2"] = new() { ["foreign"] = true };
        Assert.Equal("taken_origin", (await f.RegisterAsync("wiki2", WikiOrigin)).ErrorCode);
        Assert.Equal(HttpStatusCode.OK, (await f.RegisterAsync("wiki2", "https://wiki2.example.com")).Status);
        // a standard client of another way has the id of a later foreign app
        f.Host.Docker.Catalog.Add(("manual", "Manual", "1.0.0", false, "home", 0, null));
        f.Host.Docker.Extras["manual"] = new() { ["foreign"] = true };
        await using (var tx = await SqlTx.BeginAsync(f.Centre.Data, CancellationToken.None))
        {
            Assert.True((await StandardClients.UpsertAsync(tx, "manual", "https://manual-by-hand.example.com", new StandardPaths("/cb", "/out"), at: f.Centre.Clock.GetUtcNow())).Ok);
            await tx.CommitAsync(CancellationToken.None);
        }
        var taken = await f.RegisterAsync("manual", "https://manual.example.com");
        Assert.Equal((HttpStatusCode.Conflict, "taken_app"), (taken.Status, taken.ErrorCode));
        Assert.Equal(2, await f.CountAsync("select count(*) from foreign_clients"));
    }

    [Fact]
    public async Task The_list_of_the_door_is_what_the_host_maps_and_the_limit_is_30_calls_an_hour()
    {
        await using var f = await Foreign.StartAsync();
        var mapped = f.Services.GetRequiredService<EndpointDataSource>().Endpoints.OfType<RouteEndpoint>()
            .Where(e => e.RoutePattern.RawText is { } t && t.StartsWith(StorePaths.OidcClient))
            .SelectMany(e => (e.Metadata.GetMetadata<HttpMethodMetadata>()?.HttpMethods ?? ["*"]).Select(m => (m, e.RoutePattern.RawText!))).OrderBy(d => d.m).ToList();
        Assert.Equal([("DELETE", Door), ("POST", Door)], mapped);
        Assert.Contains(("POST", NotifyPaths.Foreign), NotifyPaths.RawDoors.Select(d => (d.Method, d.Path)));
        for (var i = 0; i < StorePaths.ClientsPerHour; i++) Assert.Equal(HttpStatusCode.OK, (await f.RemoveAsync("never-there")).Status);
        var over = await f.RemoveAsync("never-there");
        Assert.Equal((HttpStatusCode.TooManyRequests, "too_many"), (over.Status, over.ErrorCode));
        Assert.Equal((HttpStatusCode.TooManyRequests, "too_many"), ((await f.RegisterAsync()).Status, (await f.RegisterAsync()).ErrorCode));
    }

    [Fact]
    public async Task A_wrong_call_counts_as_a_call_of_the_key_a_wrong_body_too_and_nothing_of_it_stands_in_the_history()
    {
        await using var f = await Foreign.StartAsync();
        for (var i = 0; i < StorePaths.ClientsPerHour; i++)
        {
            var no = i % 3 == 0 ? await f.PostAsync("not json") : i % 3 == 1 ? await f.RegisterAsync("Not An App") : await f.RegisterAsync(origin: "http://wiki.example.com/<script>");
            Assert.Equal(HttpStatusCode.BadRequest, no.Status);
        }
        var over = await f.RegisterAsync();
        Assert.Equal((HttpStatusCode.TooManyRequests, "too_many"), (over.Status, over.ErrorCode));
        Assert.Equal((HttpStatusCode.TooManyRequests, "too_many"), ((await f.RemoveAsync("never-there")).Status, "too_many"));
        Assert.Equal(StorePaths.ClientsPerHour, await f.CountAsync("select count(*) from account_audit where event = 'store.door.client'"));
        Assert.Equal(0, await f.CountAsync("select count(*) from account_audit where event = 'store.door.client' and (detail like '%script%' or detail like '%Not An App%')"));
        Assert.Equal(0, await f.CountAsync("select count(*) from foreign_clients"));

        // a remove with a wrong app counts too
        await using var g = await Foreign.StartAsync();
        for (var i = 0; i < StorePaths.ClientsPerHour; i++) Assert.Equal(HttpStatusCode.BadRequest, (await g.RemoveAsync("Not An App")).Status);
        Assert.Equal(HttpStatusCode.TooManyRequests, (await g.RemoveAsync("wiki")).Status);
    }

    [Fact]
    public async Task The_catalog_is_asked_before_the_lock_of_the_key_and_the_transaction_are_taken()
    {
        await using var f = await Foreign.StartAsync();
        var keyId = await f.Centre.Data.ScalarAsync<Guid>("select id from connected_apps where lower(origin) = lower($1) and key_hash is not null", CancellationToken.None, StoreHost.DockerOrigin);
        var before = f.Host.Docker.Requests.Count;
        // another transaction holds the lock of this key: the call waits for it, and the catalog has been asked already
        await using var holder = await SqlTx.BeginAsync(f.Centre.Data, CancellationToken.None);
        await holder.ExecAsync("select pg_advisory_xact_lock(hashtextextended($1, 0))", CancellationToken.None, "store.door.client:" + keyId.ToString("N"));
        var call = f.RegisterAsync();
        for (var i = 0; i < 100 && f.Host.Docker.Requests.Count == before; i++) await Task.Delay(50);
        Assert.True(f.Host.Docker.Requests.Count > before, "the catalog was not asked while the lock was held");
        Assert.False(call.IsCompleted);
        await holder.CommitAsync(CancellationToken.None);
        Assert.Equal(HttpStatusCode.OK, (await call).Status);
    }

    [Fact]
    public async Task A_repeat_call_with_another_origin_is_refused_unless_it_rotates_and_then_the_sessions_end()
    {
        await using var f = await Foreign.StartAsync();
        var secret = Str(await f.RegisterAsync(), "clientSecret");
        await f.Centre.Data.ExecAsync("insert into oidc_roles (app_id, user_id, role) select id, $1, 'user' from oidc_apps where client_id = 'wiki'", CancellationToken.None, OldInstall.MemberId);
        Assert.NotNull((await SignInAsync(f, secret, f.Host.Member)).Tokens);
        Assert.Equal(1, await f.CountAsync("select count(*) from oidc_grants"));

        var moved = await f.RegisterAsync(origin: "https://wiki2.example.com");
        Assert.Equal((HttpStatusCode.Conflict, "origin_changed"), (moved.Status, moved.ErrorCode));
        Assert.Equal(1, await f.CountAsync("select count(*) from foreign_clients where origin = $1", WikiOrigin));
        Assert.Equal(1, await f.CountAsync("select count(*) from oidc_apps where client_id = 'wiki' and redirect_uris = array[$1]", Callback));
        Assert.Equal(0, await f.CountAsync("select count(*) from oidc_logouts"));
        Assert.Equal(1, await f.CountAsync("select count(*) from oidc_grants"));          // nothing ended

        // the same origin in another spelling is the same origin
        Assert.Equal(HttpStatusCode.OK, (await f.RegisterAsync(origin: WikiOrigin.ToUpperInvariant().Replace("HTTPS", "https") + "/")).Status);

        var rotated = await f.RegisterAsync(origin: "https://wiki2.example.com", extra: ",\"rotate\":true");
        Assert.Equal(HttpStatusCode.OK, rotated.Status);
        Assert.NotEqual(secret, Str(rotated, "clientSecret"));
        Assert.Equal(1, await f.CountAsync("select count(*) from foreign_clients where origin = 'https://wiki2.example.com'"));
        Assert.Equal(1, await f.CountAsync("select count(*) from oidc_apps where client_id = 'wiki' and redirect_uris = array['https://wiki2.example.com/signin-oidc']"));
        Assert.True(await f.CountAsync("select count(*) from oidc_logouts") >= 1);          // the logout is queued: the sessions of the old address end
        Assert.Equal(0, await f.CountAsync("select count(*) from oidc_tokens where app_id = (select id from oidc_apps where client_id = 'wiki')"));
        Assert.Equal(1, await f.CountAsync("select count(*) from account_audit where detail like '%app=wiki%' and detail like '%moved%'"));
    }

    // ---- the store page and the install tap ----

    [Fact]
    public async Task The_Install_tap_of_a_foreign_app_makes_no_install_code_and_sends_no_hub_link_and_the_page_shows_the_warning_not_the_rights()
    {
        await using var f = await Foreign.StartAsync();
        var store = (await f.Host.GetAsync("/store")).Html;
        Assert.Contains("Foreign app", store);
        Assert.Contains("action=\"/store/wiki/install\"", store);          // the tap is there
        Assert.Contains("action=\"/store/todo/install\"", store);
        // the base app shows what it gets, the foreign app does not
        var gets = System.Text.RegularExpressions.Regex.Matches(store, "Gets:").Count;
        Assert.True(gets > 0);          // the base app shows what it gets
        f.Host.Docker.Extras[Wiki]["foreign"] = false;          // the same app as a base app: one more line of rights
        Assert.Equal(gets + 1, System.Text.RegularExpressions.Regex.Matches((await f.Host.GetAsync("/store")).Html, "Gets:").Count);
        f.Host.Docker.Extras[Wiki]["foreign"] = true;
        var page = (await f.Host.GetAsync("/store/wiki/install")).Html;
        Assert.Contains("This app is not from the app family.", page);
        Assert.DoesNotContain("What the app gets", page);
        Assert.Contains("What the app gets", (await f.Host.GetAsync("/store/todo/install")).Html);

        var job = StoreHost.JobIdOf(await f.Host.PostAsync("/store/wiki/install", ("quick", "1")));
        var start = f.Host.Docker.Requests.Last(r => r.Method == HttpMethod.Post && r.Path.EndsWith("/installs", StringComparison.Ordinal));
        Assert.Equal(Wiki, start.Body.GetProperty("app").GetString());
        Assert.False(start.Body.TryGetProperty("hubLink", out _), "a foreign app gets no hub link");
        Assert.Equal(0, await f.CountAsync("select count(*) from app_install_codes"));
        Assert.Equal(1, await f.CountAsync("select count(*) from store_installs where app = 'wiki' and coalesce(cardinality(rights), 0) = 0"));
        Assert.Equal(1, await f.CountAsync("select count(*) from account_audit where event = 'store.install' and detail like '%foreign rights=' and detail like '%wiki%'"));
        Assert.DoesNotContain("What the app gets", (await f.Host.GetAsync("/store/installs/" + job.ToString("D"))).Html);

        // a base app still gets its code
        StoreHost.JobIdOf(await f.Host.PostAsync("/store/todo/install", ("quick", "1")));
        Assert.Equal(1, await f.CountAsync("select count(*) from app_install_codes"));
        Assert.True(f.Host.Docker.Requests.Last(r => r.Method == HttpMethod.Post && r.Path.EndsWith("/installs", StringComparison.Ordinal)).Body.TryGetProperty("hubLink", out _));
    }

    [Fact]
    public async Task A_foreign_app_is_not_connected_there_is_nothing_to_link()
    {
        await using var f = await Foreign.StartAsync();
        f.Host.Docker.Installed.Add(Wiki);
        var connect = await f.Host.PostAsync("/store/wiki/connect", ("quick", "1"));
        Assert.NotEqual(HttpStatusCode.Redirect, connect.Status);
        Assert.Equal(0, await f.CountAsync("select count(*) from app_install_codes"));
        Assert.Equal(0, await f.CountAsync("select count(*) from store_installs where app = 'wiki'"));
    }

    // ---- registering ----

    [Fact]
    public async Task A_register_answers_the_secret_and_the_notify_token_once_and_null_for_both_on_a_repeat()
    {
        await using var f = await Foreign.StartAsync();
        var first = await f.RegisterAsync();
        Assert.Equal(HttpStatusCode.OK, first.Status);
        Assert.Equal(OldInstall.IssuerAddress, Str(first, "authority"));
        Assert.Equal(JsonValueKind.Null, first.Json.GetProperty("internalUrl").ValueKind);          // the setting is not set
        Assert.Equal(Wiki, Str(first, "clientId"));
        Assert.Equal(OldInstall.IssuerAddress + NotifyPaths.Foreign, Str(first, "notifyUrl"));
        var secret = Str(first, "clientSecret");
        var token = Str(first, "notifyToken");
        Assert.True(secret.Length >= 40 && token.Length >= 40 && secret != token);
        // only hashes are stored: neither the secret nor the token stands in the database or in the history
        Assert.Equal(0, await f.CountAsync("select count(*) from oidc_apps where secret_hash = $1", secret));
        Assert.Equal(1, await f.CountAsync("select count(*) from oidc_apps where secret_hash = $1", IssuerRules.Hash(secret)));
        Assert.Equal(1, await f.CountAsync("select count(*) from foreign_clients where notify_hash = $1", IssuerRules.Hash(token)));
        Assert.Equal(0, await f.CountAsync("select count(*) from account_audit where detail like $1 or detail like $2", "%" + secret + "%", "%" + token + "%"));
        // the client is the standard kind with the default roles, RS256, the three default paths, the back channel private
        Assert.Equal(1, await f.CountAsync("select count(*) from oidc_apps where client_id = 'wiki' and kind = 'standard' and roles = array['admin','user'] and id_token_signed_response_alg = 'RS256' and redirect_uris = array[$1] and post_logout_uris = array[$2] and backchannel_uri = $3 and backchannel_private", Callback, WikiOrigin + "/signout-callback-oidc", WikiOrigin + "/backchannel-logout"));

        var again = await f.RegisterAsync();
        Assert.Equal(HttpStatusCode.OK, again.Status);
        Assert.Equal(JsonValueKind.Null, again.Json.GetProperty("clientSecret").ValueKind);
        Assert.Equal(JsonValueKind.Null, again.Json.GetProperty("notifyToken").ValueKind);
        Assert.Equal(Wiki, Str(again, "clientId"));
        Assert.Equal(1, await f.CountAsync("select count(*) from foreign_clients"));
        Assert.Equal(1, await f.CountAsync("select count(*) from oidc_apps where secret_hash = $1", IssuerRules.Hash(secret)));          // the secret is the same

        // the paths: "" is none, an own path replaces the default; the repeat call changes the addresses and keeps the secret
        var changed = await f.RegisterAsync(extra: ",\"callback\":\"/auth/cb\",\"signedOut\":\"\",\"backchannel\":\"\"");
        Assert.Equal(JsonValueKind.Null, changed.Json.GetProperty("clientSecret").ValueKind);
        Assert.Equal(1, await f.CountAsync("select count(*) from oidc_apps where client_id = 'wiki' and redirect_uris = array[$1] and post_logout_uris = '{}' and backchannel_uri is null", WikiOrigin + "/auth/cb"));
        Assert.Equal(1, await f.CountAsync("select count(*) from foreign_clients where callback = '/auth/cb' and signed_out is null and backchannel is null"));
    }

    [Fact]
    public async Task The_inner_address_is_the_setting_and_a_rotate_gives_a_new_secret_and_a_new_token_and_stops_the_old_ones()
    {
        await using var f = await Foreign.StartAsync();
        await f.Centre.Data.ExecAsync("insert into instance_settings (key, value) values ('store.hub_inner', to_jsonb($1::text))", CancellationToken.None, "http://julos:8080");
        var first = await f.RegisterAsync();
        Assert.Equal("http://julos:8080", Str(first, "internalUrl"));
        var rotated = await f.RegisterAsync(extra: ",\"rotate\":true");
        var (secret, token) = (Str(rotated, "clientSecret"), Str(rotated, "notifyToken"));
        Assert.NotEqual(Str(first, "clientSecret"), secret);
        Assert.NotEqual(Str(first, "notifyToken"), token);
        Assert.Equal(1, await f.CountAsync("select count(*) from oidc_apps where secret_hash = $1", IssuerRules.Hash(secret)));
        Assert.Equal(401, (int)(await NotifyAsync(f, Str(first, "notifyToken"), Message("admins"))).Status);
        Assert.Equal(HttpStatusCode.Accepted, (await NotifyAsync(f, token, Message("admins"))).Status);
        // a rotate of an app that is not there is just a register
        f.Host.Docker.Catalog.Add(("fresh", "Fresh", "1.0.0", false, "home", 0, null));
        f.Host.Docker.Extras["fresh"] = new() { ["foreign"] = true };
        Assert.NotEqual(JsonValueKind.Null, (await f.RegisterAsync("fresh", "https://fresh.example.com", ",\"rotate\":true")).Json.GetProperty("clientSecret").ValueKind);
    }

    // ---- signing in with the returned client ----

    private sealed record Tokens(string IdToken, string AccessToken, string? Refresh);

    private static async Task<(HttpStatusCode Status, Tokens? Tokens)> SignInAsync(Foreign f, string secret, string session, string scope = "openid profile roles offline_access")
    {
        var to = await f.Centre.VisitAsync(f.Centre.AuthorizeUrl(clientId: Wiki, redirect: Callback, scope: scope), session);
        if (!to.StartsWith(Callback + "?", StringComparison.Ordinal)) return (HttpStatusCode.Forbidden, null);          // the page of "no access", no code
        using var response = await f.Centre.TokenAsync(IssuerHost.Query(to)["code"], redirect: Callback, secret: secret, clientId: Wiki);
        var json = await response.Content.ReadAsStringAsync();
        if (response.StatusCode != HttpStatusCode.OK) return (response.StatusCode, null);
        var body = JsonDocument.Parse(json).RootElement;
        return (HttpStatusCode.OK, new Tokens(body.GetProperty("id_token").GetString()!, body.GetProperty("access_token").GetString()!, body.TryGetProperty("refresh_token", out var r) ? r.GetString() : null));
    }

    [Fact]
    public async Task A_standard_sign_in_with_the_returned_client_works_for_the_owner_who_holds_the_first_role_and_a_person_without_a_role_gets_no_code()
    {
        await using var f = await Foreign.StartAsync();
        var secret = Str(await f.RegisterAsync(), "clientSecret");
        var signed = await SignInAsync(f, secret, f.Host.Owner);
        Assert.Equal(HttpStatusCode.OK, signed.Status);
        var id = new JsonWebToken(signed.Tokens!.IdToken);
        Assert.Equal(Wiki, id.Audiences.Single());
        Assert.Equal(OldInstall.IssuerAddress, id.Issuer);
        Assert.Equal("admin", id.GetPayloadValue<string>("role"));          // the owner holds the first role (decision 124)
        Assert.Equal("RS256", id.Alg);
        Assert.NotNull(signed.Tokens.Refresh);
        // the member has no role yet; with one, they come in with it
        Assert.Equal(HttpStatusCode.Forbidden, (await SignInAsync(f, secret, f.Host.Member)).Status);
        await f.Centre.Data.ExecAsync("insert into oidc_roles (app_id, user_id, role) select id, $1, 'user' from oidc_apps where client_id = 'wiki'", CancellationToken.None, OldInstall.MemberId);
        var member = await SignInAsync(f, secret, f.Host.Member);
        Assert.Equal("user", new JsonWebToken(member.Tokens!.IdToken).GetPayloadValue<string>("role"));
        // a wrong secret is refused
        var to = await f.Centre.VisitAsync(f.Centre.AuthorizeUrl(clientId: Wiki, redirect: Callback, scope: "openid profile roles"), f.Host.Owner);
        using var refused = await f.Centre.TokenAsync(IssuerHost.Query(to)["code"], redirect: Callback, secret: "not-the-secret", clientId: Wiki);
        Assert.Equal(HttpStatusCode.Unauthorized, refused.StatusCode);
    }

    // ---- removing ----

    [Fact]
    public async Task A_remove_ends_the_sessions_the_refresh_tokens_and_the_old_secret_deletes_the_notify_token_and_a_repeat_changes_nothing()
    {
        await using var f = await Foreign.StartAsync();
        var made = await f.RegisterAsync();
        var (secret, token) = (Str(made, "clientSecret"), Str(made, "notifyToken"));
        var signed = (await SignInAsync(f, secret, f.Host.Owner)).Tokens!;
        Assert.Equal(1, await f.CountAsync("select count(*) from oidc_grants"));
        Assert.Equal(1, await f.CountAsync("select count(*) from oidc_refresh"));
        var open = await f.Centre.VisitAsync(f.Centre.AuthorizeUrl(clientId: Wiki, redirect: Callback, scope: "openid profile roles"), f.Host.Owner);          // a code that is not exchanged yet
        var code = IssuerHost.Query(open)["code"];

        var gone = await f.RemoveAsync();
        Assert.Equal(HttpStatusCode.OK, gone.Status);
        Assert.True(gone.Json.GetProperty("removed").GetBoolean());
        Assert.Equal(0, await f.CountAsync("select count(*) from oidc_apps where client_id = 'wiki'"));
        Assert.Equal(0, await f.CountAsync("select count(*) from foreign_clients"));
        Assert.Equal(0, await f.CountAsync("select count(*) from oidc_grants"));          // the sessions of the app ended
        Assert.Equal(0, await f.CountAsync("select count(*) from oidc_refresh"));
        Assert.Equal(0, await f.CountAsync("select count(*) from oidc_tokens"));
        using var old = await f.Centre.TokenAsync(code, redirect: Callback, secret: secret, clientId: Wiki);          // the old secret and the code of the client that is gone
        Assert.NotEqual(HttpStatusCode.OK, old.StatusCode);
        using var refresh = await f.Centre.Client.PostAsync("/oidc/token", new FormUrlEncodedContent(new Dictionary<string, string> { ["grant_type"] = "refresh_token", ["refresh_token"] = signed.Refresh!, ["client_id"] = Wiki, ["client_secret"] = secret }));
        Assert.NotEqual(HttpStatusCode.OK, refresh.StatusCode);
        var info = new HttpRequestMessage(HttpMethod.Get, "/oidc/userinfo");
        info.Headers.TryAddWithoutValidation("Authorization", "Bearer " + signed.AccessToken);
        using var userinfo = await f.Centre.Client.SendAsync(info);
        Assert.Equal(HttpStatusCode.Unauthorized, userinfo.StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await NotifyAsync(f, token, Message("admins"))).Status);          // the notify token went with the client

        var repeat = await f.RemoveAsync();
        Assert.Equal(HttpStatusCode.OK, repeat.Status);
        Assert.False(repeat.Json.GetProperty("removed").GetBoolean());          // idempotent
        Assert.Equal("bad_request", (await StoreDoorTests.SendAsync(f.Host, HttpMethod.Delete, Door, null, f.Key)).ErrorCode);          // no app
        // a new register after the remove is a new client with a new secret
        var again = await f.RegisterAsync();
        Assert.NotEqual(JsonValueKind.Null, again.Json.GetProperty("clientSecret").ValueKind);
        Assert.NotEqual(secret, Str(again, "clientSecret"));
    }

    [Fact]
    public async Task A_remove_never_touches_a_client_this_door_did_not_make()
    {
        await using var f = await Foreign.StartAsync();
        await using (var tx = await SqlTx.BeginAsync(f.Centre.Data, CancellationToken.None))
        {
            Assert.True((await StandardClients.UpsertAsync(tx, "by-hand", "https://by-hand.example.com", new StandardPaths("/cb", "/out"), at: f.Centre.Clock.GetUtcNow())).Ok);
            await tx.CommitAsync(CancellationToken.None);
        }
        var none = await f.RemoveAsync("by-hand");
        Assert.False(none.Json.GetProperty("removed").GetBoolean());
        Assert.Equal(1, await f.CountAsync("select count(*) from oidc_apps where client_id = 'by-hand'"));
        Assert.Equal("bad_request", (await f.RemoveAsync(OldInstall.AppClientId)).ErrorCode);          // the client id of a base app is no id of a foreign app, and it is not removed either
        Assert.Equal(1, await f.CountAsync("select count(*) from oidc_apps where client_id = $1", OldInstall.AppClientId));
    }

    // ---- the messages ----

    private static string Message(string audience, string title = "A page changed", string? to = null, string? link = null, string? key = null, string severity = "info", string text = "Somebody edited it.") =>
        JsonSerializer.Serialize(new Dictionary<string, object?> { ["title"] = title, ["text"] = text, ["severity"] = severity, ["audience"] = audience, ["to"] = to, ["link"] = link, ["key"] = key });

    private static async Task<(HttpStatusCode Status, JsonElement Body, string? Code, string? Dropped)> NotifyAsync(Foreign f, string? token, string body)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, NotifyPaths.Foreign) { Content = new StringContent(body, Encoding.UTF8, "application/json") };
        if (token is not null) request.Headers.TryAddWithoutValidation("Authorization", "Bearer " + token);
        using var response = await f.Centre.Client.SendAsync(request);
        var raw = await response.Content.ReadAsStringAsync();
        JsonElement json = default;
        if (raw.Length > 0) { try { json = JsonDocument.Parse(raw).RootElement.Clone(); } catch (JsonException) { } }
        // the guard's own refusal (a token that does not pass) has the base's shape {"error":"unauthorized"}, the door's own {"error":{"code"}}
        return (response.StatusCode, json, json.ValueKind == JsonValueKind.Object && json.TryGetProperty("error", out var e) ? e.ValueKind == JsonValueKind.Object ? e.GetProperty("code").GetString() : e.GetString() : null,
            json.ValueKind == JsonValueKind.Object && json.TryGetProperty("dropped", out var d) ? d.GetString() : null);
    }

    private static Task<long> NoticesAsync(Foreign f, Guid user) => f.CountAsync("select count(*) from notifications where user_id = $1 and kind = 'app.notice'", user);

    /// <summary>A client with the made-up people: the owner (the first role without a row), the member with <c>user</c> and the guest with no role.</summary>
    private static async Task<string> MadeAsync(Foreign f)
    {
        var token = Str(await f.RegisterAsync(), "notifyToken");
        await f.Centre.Data.ExecAsync("insert into oidc_roles (app_id, user_id, role) select id, $1, 'user' from oidc_apps where client_id = 'wiki'", CancellationToken.None, OldInstall.MemberId);
        return token;
    }

    [Fact]
    public async Task The_notify_door_refuses_a_wrong_missing_or_foreign_token_and_a_key_of_a_connected_app_with_a_401()
    {
        await using var f = await Foreign.StartAsync();
        var token = await MadeAsync(f);
        foreach (var bad in new string?[] { null, "wrong-token-0123456789-abcdefghij", f.Key, Str(await f.RegisterAsync(), "clientId") })
            Assert.Equal(HttpStatusCode.Unauthorized, (await NotifyAsync(f, bad, Message("admins"))).Status);
        Assert.Equal(0, await NoticesAsync(f, OldInstall.OwnerId));
        // the token of the door of the apps of the family does not open this door and the other way round
        var family = new HttpRequestMessage(HttpMethod.Post, NotifyPaths.Path) { Content = new StringContent("{}", Encoding.UTF8, "application/json") };
        family.Headers.TryAddWithoutValidation("Authorization", "Bearer " + token);
        using (var answer = await f.Centre.Client.SendAsync(family)) Assert.Equal(HttpStatusCode.Unauthorized, answer.StatusCode);
        Assert.Equal(HttpStatusCode.Accepted, (await NotifyAsync(f, token, Message("admins"))).Status);
        // the spelling of the path does not matter to the check
        using var spelled = new HttpRequestMessage(HttpMethod.Post, NotifyPaths.Foreign.ToUpperInvariant() + "/") { Content = new StringContent(Message("admins", title: "Again"), Encoding.UTF8, "application/json") };
        spelled.Headers.TryAddWithoutValidation("Authorization", "Bearer wrong-token-0123456789-abcdefghij");
        using (var answer = await f.Centre.Client.SendAsync(spelled)) Assert.Equal(HttpStatusCode.Unauthorized, answer.StatusCode);
    }

    [Fact]
    public async Task Everyone_reaches_every_holder_of_a_role_past_fifty_up_to_a_hard_cap_of_500()
    {
        await using var f = await Foreign.StartAsync();
        var token = Str(await f.RegisterAsync(), "notifyToken");
        await f.Centre.Data.ExecAsync("insert into users (id, name, password_hash, totp_secret) select gen_random_uuid(), 'crowd-' || g, 'x', 'x' from generate_series(1, 120) g", CancellationToken.None);
        await f.Centre.Data.ExecAsync("insert into oidc_roles (app_id, user_id, role) select (select id from oidc_apps where client_id = 'wiki'), id, 'user' from users where name like 'crowd-%'", CancellationToken.None);
        var all = await NotifyAsync(f, token, Message("everyone", title: "To the whole team"));
        Assert.Equal(HttpStatusCode.Accepted, all.Status);
        Assert.True(all.Body.GetProperty("results").GetArrayLength() >= 120, "the 50 cap is gone");
        // the hard cap: 570 holders, 500 results (the limits of the delivery, 20 an hour for the client and 5 for a person, are NoticeDelivery's and stay)
        await f.Centre.Data.ExecAsync("insert into users (id, name, password_hash, totp_secret) select gen_random_uuid(), 'more-' || g, 'x', 'x' from generate_series(1, 450) g", CancellationToken.None);
        await f.Centre.Data.ExecAsync("insert into oidc_roles (app_id, user_id, role) select (select id from oidc_apps where client_id = 'wiki'), id, 'user' from users where name like 'more-%'", CancellationToken.None);
        var capped = await NotifyAsync(f, token, Message("everyone", title: "Again"));
        Assert.Equal(HttpStatusCode.Accepted, capped.Status);
        Assert.Equal(NotifyRules.MaxForeignRecipients, capped.Body.GetProperty("results").GetArrayLength());
    }

    [Fact]
    public async Task Admins_reach_only_the_first_role_everyone_every_role_and_a_person_only_with_a_role_and_a_disabled_client_gets_403()
    {
        await using var f = await Foreign.StartAsync();
        var token = await MadeAsync(f);
        var admins = await NotifyAsync(f, token, Message("admins"));
        Assert.Equal(HttpStatusCode.Accepted, admins.Status);
        Assert.Equal(1, admins.Body.GetProperty("results").GetArrayLength());
        Assert.Equal(1, await NoticesAsync(f, OldInstall.OwnerId));          // the owner holds the first role
        Assert.Equal(0, await NoticesAsync(f, OldInstall.MemberId));         // the member holds "user"
        Assert.Equal(0, await NoticesAsync(f, OldInstall.GuestId));
        // a person who holds the first role by a row is an admin too
        await f.Centre.Data.ExecAsync("update oidc_roles set role = 'admin' where app_id = (select id from oidc_apps where client_id = 'wiki') and user_id = $1", CancellationToken.None, OldInstall.MemberId);
        Assert.Equal(2, (await NotifyAsync(f, token, Message("admins", title: "Second"))).Body.GetProperty("results").GetArrayLength());
        await f.Centre.Data.ExecAsync("update oidc_roles set role = 'user' where app_id = (select id from oidc_apps where client_id = 'wiki') and user_id = $1", CancellationToken.None, OldInstall.MemberId);

        var everyone = await NotifyAsync(f, token, Message("everyone", title: "For all"));
        Assert.Equal(2, everyone.Body.GetProperty("results").GetArrayLength());
        Assert.Equal(0, await NoticesAsync(f, OldInstall.GuestId));          // no role, no message

        // a person: the sub at JulOS, only when they hold a role
        var none = await NotifyAsync(f, token, Message("person", title: "To the guest", to: OldInstall.GuestSub.ToString()));
        Assert.Equal((HttpStatusCode.Accepted, "no_recipient"), (none.Status, none.Dropped));
        Assert.Equal(0, await NoticesAsync(f, OldInstall.GuestId));
        var unknown = await NotifyAsync(f, token, Message("person", title: "Nobody", to: Guid.NewGuid().ToString()));
        Assert.Equal("no_recipient", unknown.Dropped);          // the same answer as for a person without a role
        var member = await NotifyAsync(f, token, Message("person", title: "To the member", to: OldInstall.MemberSub.ToString()));
        Assert.Equal(1, member.Body.GetProperty("results").GetArrayLength());
        Assert.Equal("hub", member.Body.GetProperty("results")[0].GetProperty("delivered").GetString());
        Assert.Equal(3, await NoticesAsync(f, OldInstall.MemberId));          // the second "admins" (as an admin), "everyone" and the one to them

        await f.Centre.Data.ExecAsync("update oidc_apps set enabled = false where client_id = 'wiki'", CancellationToken.None);
        var off = await NotifyAsync(f, token, Message("admins", title: "Blocked"));
        Assert.Equal((HttpStatusCode.Forbidden, "app_disabled"), (off.Status, off.Code));
    }

    [Fact]
    public async Task A_link_must_be_a_path_or_an_address_on_the_clients_own_origin_the_title_leads_with_the_apps_name_and_the_severity_is_the_level()
    {
        await using var f = await Foreign.StartAsync();
        var token = await MadeAsync(f);
        string? Link() => f.Centre.Data.ScalarAsync<string>("select link from notifications where user_id = $1 and kind = 'app.notice' order by id desc limit 1", CancellationToken.None, OldInstall.OwnerId).GetAwaiter().GetResult();
        foreach (var bad in new[] { "https://other.example.com/page", "http://wiki.example.com/page", "//other.example.com/x", "https://wiki.example.com.other.example.com/x", "https://wiki.example.com@other.example.com/x", "https://user@wiki.example.com/x", "https://wiki.example.com:8443/x", "javascript:alert(1)", "page", "/a b", "/a\\b" })
        {
            var no = await NotifyAsync(f, token, Message("admins", link: bad));
            Assert.True(no.Code == "bad_link", bad + " -> " + no.Status);
        }
        Assert.Equal(0, await NoticesAsync(f, OldInstall.OwnerId));
        Assert.Equal(HttpStatusCode.Accepted, (await NotifyAsync(f, token, Message("admins", title: "One", link: "/pages/7?x=1", severity: "success"))).Status);
        Assert.Equal(WikiOrigin + "/pages/7?x=1", Link());
        Assert.Equal(HttpStatusCode.Accepted, (await NotifyAsync(f, token, Message("admins", title: "Two", link: WikiOrigin + "/pages/8#top", severity: "error"))).Status);
        Assert.Equal(WikiOrigin + "/pages/8", Link());
        Assert.Equal(1, await f.CountAsync("select count(*) from notifications where user_id = $1 and title = 'Wiki: One' and level = 'ok'", OldInstall.OwnerId));
        Assert.Equal(1, await f.CountAsync("select count(*) from notifications where user_id = $1 and title = 'Wiki: Two' and level = 'danger'", OldInstall.OwnerId));
        await NotifyAsync(f, token, Message("admins", title: "Three", severity: "warning"));
        Assert.Equal(1, await f.CountAsync("select count(*) from notifications where user_id = $1 and title = 'Wiki: Three' and level = 'warn'", OldInstall.OwnerId));
    }

    [Fact]
    public async Task The_body_is_checked_and_what_does_not_fit_the_bell_is_cut_not_refused_and_a_key_drops_a_repeat()
    {
        await using var f = await Foreign.StartAsync();
        var token = await MadeAsync(f);
        string[] wrong =
        [
            Message("admins", title: ""), Message("admins", title: new string('t', 201)), Message("admins", title: "two\nlines"), Message("admins", text: new string('x', 2001)), Message("admins", severity: "fatal"), Message("admins", key: ""),
            Message("everybody"), Message("person", to: "not-a-sub"), Message("person"), "[1]", "{\"title\":5,\"audience\":\"admins\"}", "{\"title\":\"x\",\"audience\":\"admins\",\"severity\":3}",
        ];
        foreach (var body in wrong) Assert.True((await NotifyAsync(f, token, body)).Status == HttpStatusCode.BadRequest, body);
        Assert.Equal(0, await NoticesAsync(f, OldInstall.OwnerId));
        var long200 = await NotifyAsync(f, token, Message("admins", title: new string('t', 200), text: new string('x', 2000)));
        Assert.Equal(HttpStatusCode.Accepted, long200.Status);          // 200 and 2000 are the limits and pass
        Assert.Equal(1, await f.CountAsync("select count(*) from notifications where user_id = $1 and length(title) <= 120 and title like 'Wiki: ttt%…' and length(body) = 300", OldInstall.OwnerId));
        // an empty text is fine
        Assert.Equal(HttpStatusCode.Accepted, (await NotifyAsync(f, token, Message("admins", title: "No text", text: ""))).Status);
        // the same key for the same audience is dropped; another audience or key is not
        var one = await NotifyAsync(f, token, Message("admins", title: "Keyed", key: "k-1"));
        Assert.Equal((HttpStatusCode.Accepted, null), (one.Status, one.Dropped));
        var dup = await NotifyAsync(f, token, Message("admins", title: "Keyed", key: "k-1"));
        Assert.Equal((HttpStatusCode.Accepted, "duplicate"), (dup.Status, dup.Dropped));
        Assert.Equal(1, await f.CountAsync("select count(*) from notifications where user_id = $1 and title = 'Wiki: Keyed'", OldInstall.OwnerId));
        Assert.Null((await NotifyAsync(f, token, Message("everyone", title: "Keyed", key: "k-1"))).Dropped);
        // a body over 8 KB is refused before it is read
        Assert.True((await NotifyAsync(f, token, Message("admins", text: new string('x', 9000)))).Status is HttpStatusCode.RequestEntityTooLarge or HttpStatusCode.BadRequest);
        // the limits of the apps of the family hold: 20 an hour for the client
        var sent = 0;
        for (var i = 0; i < 25; i++) if ((await NotifyAsync(f, token, Message("admins", title: "n" + i))).Status == HttpStatusCode.Accepted) sent++;
        Assert.InRange(sent, 1, 19);
        Assert.Equal(HttpStatusCode.TooManyRequests, (await NotifyAsync(f, token, Message("admins", title: "over"))).Status);
    }

    [Fact]
    public async Task A_new_secret_from_the_centre_makes_the_notify_token_worthless()
    {
        await using var f = await Foreign.StartAsync();
        var token = await MadeAsync(f);
        Assert.Equal(HttpStatusCode.Accepted, (await NotifyAsync(f, token, Message("admins"))).Status);
        await using (var tx = await SqlTx.BeginAsync(f.Centre.Data, CancellationToken.None))
        {
            var id = (await tx.QueryAsync("select id from oidc_apps where client_id = 'wiki'", r => r.GetGuid(0), CancellationToken.None))[0];
            Assert.NotNull(await AppRegistry.NewSecretAsync(tx, id, f.Centre.Clock.GetUtcNow().AddMinutes(1), CancellationToken.None));
            await tx.CommitAsync(CancellationToken.None);
        }
        Assert.Equal(HttpStatusCode.Unauthorized, (await NotifyAsync(f, token, Message("admins", title: "Late"))).Status);
        var rotated = await f.RegisterAsync(extra: ",\"rotate\":true");          // the way back: a new pair
        Assert.Equal(HttpStatusCode.Accepted, (await NotifyAsync(f, Str(rotated, "notifyToken"), Message("admins", title: "Back"))).Status);
    }

    // ---- the roles the app declares ----

    private static ForeignRolesWorker Worker(Foreign f) =>
        new(f.Services.GetRequiredService<IServiceScopeFactory>(), f.Services.GetRequiredService<JulOS.Desktop.AboutClient>(), NullLogger<ForeignRolesWorker>.Instance);

    private static Task<string> RolesAsync(Foreign f) => f.Centre.Data.ScalarAsync<string>("select array_to_string(roles, ',') from oidc_apps where client_id = 'wiki'", CancellationToken.None)!;

    [Fact]
    public async Task A_declared_list_of_roles_only_adds_at_the_end_nobody_loses_a_role_and_the_first_role_and_the_default_role_stay()
    {
        await using var f = await Foreign.StartAsync();
        var secret = Str(await f.RegisterAsync(), "clientSecret");
        await f.Centre.Data.ExecAsync("insert into oidc_roles (app_id, user_id, role) select id, $1, 'user' from oidc_apps where client_id = 'wiki'", CancellationToken.None, OldInstall.MemberId);
        Assert.NotNull((await SignInAsync(f, secret, f.Host.Member)).Tokens);
        Assert.Equal(1, await f.CountAsync("select count(*) from oidc_grants"));

        // the app lists only "owner": it is appended LAST, the top role stays "admin" and the people who come in by themselves still get "user"
        f.Host.Apps.Apis["wiki.example.com"] = (HttpStatusCode.OK, "{\"roles\":[\"owner\"]}");
        Assert.Equal(1, await Worker(f).RoundAsync(CancellationToken.None));
        Assert.Equal("admin,user,owner", await RolesAsync(f));
        Assert.Equal("user", await f.Centre.Data.ScalarAsync<string>("select coalesce(default_role, (roles)[array_length(roles, 1)]) from oidc_apps where client_id = 'wiki'", CancellationToken.None));
        Assert.Equal("user", await f.Centre.Data.ScalarAsync<string>("select default_role from oidc_apps where client_id = 'wiki'", CancellationToken.None));          // pinned, so "owner" never became it
        Assert.Equal("admin", new JsonWebToken((await SignInAsync(f, secret, f.Host.Owner)).Tokens!.IdToken).GetPayloadValue<string>("role"));          // the owner still holds the first role
        Assert.Equal(1, await f.CountAsync("select count(*) from oidc_roles where app_id = (select id from oidc_apps where client_id = 'wiki') and user_id = $1 and role = 'user'", OldInstall.MemberId));
        Assert.Equal(2, await f.CountAsync("select count(*) from oidc_grants"));          // the member's session did not end (and the owner's began)
        Assert.Equal(0, await f.CountAsync("select count(*) from oidc_logouts"));

        // another list: objects and strings, a role it had already, a role the app dropped (it is not removed) and a new one; the order of the new ones is the app's
        f.Host.Apps.Apis["wiki.example.com"] = (HttpStatusCode.OK, "{\"roles\":[\"owner\",{\"key\":\"editor\"},\"admin\"]}");
        Assert.Equal(1, await Worker(f).RoundAsync(CancellationToken.None));
        Assert.Equal("admin,user,owner,editor", await RolesAsync(f));
        // the same list, or a list that only has roles it has, changes nothing
        Assert.Equal(0, await Worker(f).RoundAsync(CancellationToken.None));
        f.Host.Apps.Apis["wiki.example.com"] = (HttpStatusCode.OK, "{\"roles\":[\"editor\",\"admin\"]}");
        Assert.Equal(0, await Worker(f).RoundAsync(CancellationToken.None));
        Assert.Equal("admin,user,owner,editor", await RolesAsync(f));
        Assert.Equal(1, await f.CountAsync("select count(*) from foreign_clients where roles_from_app and roles_read_at is not null"));
        Assert.Equal(0, await f.CountAsync("select count(*) from oidc_logouts"));
    }

    [Fact]
    public async Task The_roles_stop_at_twelve_and_the_owner_sets_a_default_role_that_stays()
    {
        await using var f = await Foreign.StartAsync();
        await f.RegisterAsync();
        await f.Centre.Data.ExecAsync("update oidc_apps set default_role = 'admin' where client_id = 'wiki'", CancellationToken.None);
        f.Host.Apps.Apis["wiki.example.com"] = (HttpStatusCode.OK, "{\"roles\":[" + string.Join(",", Enumerable.Range(0, 12).Select(i => "\"r" + i + "\"")) + "]}");
        Assert.Equal(1, await Worker(f).RoundAsync(CancellationToken.None));
        Assert.Equal("admin,user,r0,r1,r2,r3,r4,r5,r6,r7,r8,r9", await RolesAsync(f));
        Assert.Equal("admin", await f.Centre.Data.ScalarAsync<string>("select default_role from oidc_apps where client_id = 'wiki'", CancellationToken.None));
    }

    [Fact]
    public async Task An_app_that_does_not_answer_declares_nothing_or_declares_a_wrong_list_keeps_its_roles()
    {
        await using var f = await Foreign.StartAsync();
        await f.RegisterAsync();
        Assert.Equal(0, await Worker(f).RoundAsync(CancellationToken.None));          // unreachable (no answer at all)
        Assert.Equal("admin,user", await RolesAsync(f));
        string[] unusable =
        [
            "{\"name\":\"Wiki\"}", "{\"roles\":[]}", "{\"roles\":\"admin\"}", "{\"roles\":[\"Bad Role!\"]}", "{\"roles\":[\"a\",\"a\"]}", "{\"roles\":[1]}", "{\"roles\":[\"ok\",\"\"]}", "[\"admin\"]", "not json",
            "{\"roles\":[" + string.Join(",", Enumerable.Range(0, 13).Select(i => "\"r" + i + "\"")) + "]}",
        ];
        foreach (var body in unusable)
        {
            f.Host.Apps.Apis["wiki.example.com"] = (HttpStatusCode.OK, body);
            Assert.Equal(0, await Worker(f).RoundAsync(CancellationToken.None));
            Assert.Equal("admin,user", await RolesAsync(f));
        }
        f.Host.Apps.Apis["wiki.example.com"] = (HttpStatusCode.InternalServerError, "{\"roles\":[\"owner\"]}");
        Assert.Equal(0, await Worker(f).RoundAsync(CancellationToken.None));
        Assert.Equal("admin,user", await RolesAsync(f));
        // later it answers again; and when it later says nothing, the last list stays
        f.Host.Apps.Apis["wiki.example.com"] = (HttpStatusCode.OK, "{\"roles\":[\"boss\",\"worker\"]}");
        Assert.Equal(1, await Worker(f).RoundAsync(CancellationToken.None));
        f.Host.Apps.Apis.Remove("wiki.example.com");
        Assert.Equal(0, await Worker(f).RoundAsync(CancellationToken.None));
        Assert.Equal("admin,user,boss,worker", await RolesAsync(f));
    }

    [Fact]
    public async Task A_client_that_is_gone_is_not_asked_and_the_roles_read_never_changes_a_client_of_another_way()
    {
        await using var f = await Foreign.StartAsync();
        await f.RegisterAsync();
        await using (var tx = await SqlTx.BeginAsync(f.Centre.Data, CancellationToken.None))
        {
            Assert.True((await StandardClients.UpsertAsync(tx, "by-hand", "https://by-hand.example.com", new StandardPaths("/cb", "/out"), at: f.Centre.Clock.GetUtcNow())).Ok);
            await tx.CommitAsync(CancellationToken.None);
        }
        f.Host.Apps.Apis["by-hand.example.com"] = (HttpStatusCode.OK, "{\"roles\":[\"x\",\"y\"]}");
        f.Host.Apps.Apis["wiki.example.com"] = (HttpStatusCode.OK, "{\"roles\":[\"x\",\"y\"]}");
        Assert.Equal(1, await Worker(f).RoundAsync(CancellationToken.None));
        Assert.Equal("admin,user", await f.Centre.Data.ScalarAsync<string>("select array_to_string(roles, ',') from oidc_apps where client_id = 'by-hand'", CancellationToken.None));
        await f.RemoveAsync();
        f.Host.Apps.Asked.Clear();
        Assert.Equal(0, await Worker(f).RoundAsync(CancellationToken.None));
        Assert.Empty(f.Host.Apps.Asked);
    }

    // ---- the store page ----

    [Fact]
    public async Task The_tile_of_a_foreign_app_has_the_badge_and_its_install_page_says_it_is_not_from_the_app_family_and_a_base_app_has_no_such_line()
    {
        await using var f = await Foreign.StartAsync();
        var store = await f.Host.GetAsync("/store");
        Assert.Equal(HttpStatusCode.OK, store.Status);
        Assert.Single(System.Text.RegularExpressions.Regex.Matches(store.Html, "Foreign app"));          // the tile of the wiki; "board" has "yes" and is none
        var page = await f.Host.GetAsync("/store/wiki/install");
        Assert.Contains("This app is not from the app family.", page.Html);
        Assert.DoesNotContain("access to Docker", page.Html);          // the catalog has no field that says an entry asks for the Docker socket (docs/INSTALL-CONTRACT.md), so the page says nothing of it (decision 142)
        Assert.DoesNotContain("not from the app family", (await f.Host.GetAsync("/store/todo/install")).Html);
        Assert.DoesNotContain("not from the app family", (await f.Host.GetAsync("/store/board/install")).Html);
        // German: the texts exist in both languages
        using var request = new HttpRequestMessage(HttpMethod.Get, "/store/wiki/install");
        request.Headers.Add("Cookie", Base.Service.Cookies.SessionName(new Base.Service.AppId(JulOSHost.AppIdValue), https: false) + "=" + f.Host.Owner);
        request.Headers.Add("Accept-Language", "de");
        using var german = await f.Centre.Client.SendAsync(request);
        Assert.Contains("Diese App kommt nicht aus der App-Familie.", await german.Content.ReadAsStringAsync());
    }

    // ---- a foreign app with no web page (decision 141) ----

    [Fact]
    public async Task A_foreign_app_with_no_web_page_shows_the_line_and_no_address_field_and_installs_with_no_host()
    {
        await using var f = await Foreign.StartAsync();
        f.Host.Docker.NoPage.Add(Wiki);
        var page = (await f.Host.GetAsync("/store/wiki/install")).Html;
        Assert.Contains("not from the app family", page);
        Assert.Contains("This app has no web page; it is installed without an address.", page);
        Assert.DoesNotContain("name=\"host\"", page);
        Assert.DoesNotContain("name=\"reach\"", page);
        Assert.DoesNotContain("name=\"protected\"", page);
        Assert.Contains("name=\"nopage\"", page);
        var proposals = f.Host.Docker.Requests.Count(r => r.Path.Contains("/proposal/"));

        var job = StoreHost.JobIdOf(await f.Host.PostAsync("/store/wiki/install", ("nopage", "1")));
        Assert.Equal(proposals, f.Host.Docker.Requests.Count(r => r.Path.Contains("/proposal/")));          // no proposal asked again
        var start = f.Host.Docker.Requests.Last(r => r.Method == HttpMethod.Post && r.Path.EndsWith("/installs", StringComparison.Ordinal));
        Assert.Equal(Wiki, start.Body.GetProperty("app").GetString());
        Assert.False(start.Body.TryGetProperty("host", out _));
        Assert.False(start.Body.TryGetProperty("hubLink", out _));
        Assert.Equal(1, await f.CountAsync("select count(*) from store_installs where app = 'wiki' and host is null and origin is null"));
        Assert.Equal(0, await f.CountAsync("select count(*) from app_install_codes"));
        Assert.Contains("Wiki", (await f.Host.GetAsync("/store/installs/" + job.ToString("D"))).Html);
    }

    [Fact]
    public async Task The_tile_of_a_foreign_app_with_no_web_page_installs_too_and_a_family_app_with_no_page_shows_an_error_and_an_unknown_id_stays_not_found()
    {
        await using var f = await Foreign.StartAsync();
        f.Host.Docker.NoPage.Add(Wiki);
        f.Host.Docker.NoPage.Add("todo");
        StoreHost.JobIdOf(await f.Host.PostAsync("/store/wiki/install", ("quick", "1")));
        Assert.False(f.Host.Docker.Requests.Last(r => r.Method == HttpMethod.Post && r.Path.EndsWith("/installs", StringComparison.Ordinal)).Body.TryGetProperty("host", out _));
        Assert.Equal(1, await f.CountAsync("select count(*) from store_installs where app = 'wiki' and host is null"));

        var family = await f.Host.GetAsync("/store/todo/install");
        Assert.Contains("The docker app cannot propose an address for this app", family.Html);
        Assert.DoesNotContain("name=\"host\"", family.Html);
        var tap = await f.Host.PostAsync("/store/todo/install", ("quick", "1"));
        Assert.NotEqual(HttpStatusCode.Redirect, tap.Status);
        Assert.Equal(0, await f.CountAsync("select count(*) from store_installs where app = 'todo'"));

        Assert.Equal(HttpStatusCode.NotFound, (await f.Host.GetAsync("/store/nothing/install")).Status);
    }
}

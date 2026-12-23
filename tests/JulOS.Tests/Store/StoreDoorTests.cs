using System.Net;
using System.Text;
using System.Text.Json;
using Base.Accounts;
using Base.Data;
using JulOS.Links;
using JulOS.Store;
using JulOS.Tests.Import;
using JulOS.Tests.Links;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;

namespace JulOS.Tests.Store;

/// <summary>
/// The door of the docker app's MCP tools (decision 119): <c>POST /api/store/v1/link-code</c> and <c>GET /api/store/v1/link-state</c>. Only the key of a live link that holds <c>install</c> at the address that is <c>store.dockerapp_origin</c> comes in; the code carries the plain rights
/// and the strong ones are answered as pending; the right <c>install</c> is given to that address alone. Every address, key and code here is made up (SEC-06).
/// </summary>
public class StoreDoorTests
{
    private const string Code = StorePaths.LinkCode, State = StorePaths.LinkState;

    internal sealed record Answer(HttpStatusCode Status, string Raw, JsonElement Json)
    {
        public string? ErrorCode => Json.ValueKind == JsonValueKind.Object && Json.TryGetProperty("error", out var e) ? e.GetProperty("code").GetString() : null;
    }

    /// <summary>A live link of an app with these rights at this address, with a key of its own (a row as the base's connect writes it).</summary>
    internal static async Task<string> KeyAsync(StoreHost h, string origin = StoreHost.DockerOrigin, string scopes = "install")
    {
        var key = ConnectRules.NewKey();
        await h.Links.Centre.Data.ExecAsync("insert into connected_apps (id, origin, name, return_uri, scopes, key_hash, linked_at, client_id, base_url) values ($1, $2, 'Docker', $3, $4, $5, now(), 'docker-app', $6)",
            CancellationToken.None, Guid.NewGuid(), origin, origin + "/connect/back", scopes.Split(','), ConnectRules.Hash(key), OldInstall.IssuerAddress);
        return key;
    }

    internal static async Task<Answer> SendAsync(StoreHost h, HttpMethod method, string path, string? body, string? key)
    {
        using var request = new HttpRequestMessage(method, path);
        if (body is not null) request.Content = new StringContent(body, Encoding.UTF8, "application/json");
        if (key is not null) request.Headers.TryAddWithoutValidation("Authorization", "Bearer " + key);
        using var response = await h.Links.Centre.Client.SendAsync(request);
        var raw = await response.Content.ReadAsStringAsync();
        return new(response.StatusCode, raw, raw.Length > 0 && raw[0] == '{' ? JsonDocument.Parse(raw).RootElement.Clone() : default);
    }

    /// <summary>
    /// Asks for a code. By default the docker app says the app's stack runs at the very address asked for (the only address a code is made for, decision 122); <paramref name="stackAddress"/> false leaves the catalog as the test set it
    /// (the address it holds, or none).
    /// </summary>
    private static Task<Answer> CodeAsync(StoreHost h, string key, string app = "todo", string origin = "https://todo.example.com", string? extra = null, bool stackAddress = true)
    {
        if (stackAddress && h.Docker.Catalog.Any(a => a.Id == app)) { h.Docker.Installed.Add(app); h.Docker.Addresses[app] = origin; }
        return SendAsync(h, HttpMethod.Post, Code, $"{{\"app\":\"{app}\",\"origin\":\"{origin}\"{extra}}}", key);
    }

    private static string CodeOf(Answer a) => a.Json.GetProperty("code").GetString()!;

    private static async Task<StoreHost> HostAsync()
    {
        var h = await StoreHost.StartAsync();
        h.Docker.Catalog.Add(("ai", "AI app", "1.0.0", true, "home", 0, null));
        return h;
    }

    // ---- who comes in ----

    [Fact]
    public async Task The_door_refuses_no_key_a_wrong_key_a_key_without_install_a_key_of_another_address_and_a_revoked_one()
    {
        await using var h = await HostAsync();
        var good = await KeyAsync(h);
        Assert.Equal(HttpStatusCode.OK, (await CodeAsync(h, good)).Status);
        foreach (var key in new string?[] { null, "cak_not-a-key-of-anybody", await KeyAsync(h, "https://other.example.com", "tools"), await KeyAsync(h, "https://elsewhere.example.com", "install") })
        {
            var no = await CodeAsync(h, key!);
            Assert.Equal(HttpStatusCode.Unauthorized, no.Status);
            Assert.Equal("unauthorized", no.ErrorCode);          // a key with the right at an address that is not the docker app's: no
            Assert.Equal(HttpStatusCode.Unauthorized, (await SendAsync(h, HttpMethod.Get, State + "?origin=https://todo.example.com", null, key)).Status);
        }
        // the address of the docker app is the setting NOW: another one makes the old key worthless
        await h.Links.Centre.Data.ExecAsync("update instance_settings set value = to_jsonb('https://moved.example.com'::text) where key = 'store.dockerapp_origin'", CancellationToken.None);
        Assert.Equal(HttpStatusCode.Unauthorized, (await CodeAsync(h, good)).Status);
        await h.Links.Centre.Data.ExecAsync("update instance_settings set value = to_jsonb($1::text) where key = 'store.dockerapp_origin'", CancellationToken.None, StoreHost.DockerOrigin);
        Assert.Equal(HttpStatusCode.OK, (await CodeAsync(h, good)).Status);
        await h.Links.Centre.Data.ExecAsync("update connected_apps set key_hash = null, revoked_at = now() where origin = $1", CancellationToken.None, StoreHost.DockerOrigin);
        Assert.Equal(HttpStatusCode.Unauthorized, (await CodeAsync(h, good)).Status);
        Assert.Equal(1, await h.Links.CountAsync("select count(*) from app_install_codes where origin = 'https://todo.example.com'"));          // none of the refusals made a code beside the one
    }

    [Fact]
    public async Task A_body_over_2_KB_and_a_body_that_is_no_object_are_refused_before_anything_is_made()
    {
        await using var h = await HostAsync();
        var key = await KeyAsync(h);
        var large = await SendAsync(h, HttpMethod.Post, Code, "{\"app\":\"todo\",\"origin\":\"https://todo.example.com\",\"label\":\"" + new string('x', StorePaths.BodyCap) + "\"}", key);
        Assert.Equal(HttpStatusCode.RequestEntityTooLarge, large.Status);
        Assert.Equal("request_too_large", large.ErrorCode);
        Assert.Equal("bad_request", (await SendAsync(h, HttpMethod.Post, Code, "[1]", key)).ErrorCode);
        Assert.Equal("bad_request", (await SendAsync(h, HttpMethod.Post, Code, "not json", key)).ErrorCode);
        Assert.Equal("bad_request", (await SendAsync(h, HttpMethod.Post, Code, "{\"origin\":\"https://todo.example.com\"}", key)).ErrorCode);          // no app
        Assert.Equal("bad_request", (await CodeAsync(h, key, extra: ",\"label\":5")).ErrorCode);
        Assert.Equal("bad_request", (await CodeAsync(h, key, app: "Not An App")).ErrorCode);
        Assert.Equal(0, await h.Links.CountAsync("select count(*) from app_install_codes"));
    }

    // ---- the checks of the code ----

    [Fact]
    public async Task An_app_that_is_not_in_the_catalog_or_that_JulOS_never_links_in_place_is_not_in_catalog()
    {
        await using var h = await HostAsync();
        var key = await KeyAsync(h);
        foreach (var app in new[] { "nothing-like-it", "docker-app", "caddy", "julos" })
        {
            var no = await CodeAsync(h, key, app);
            Assert.Equal((HttpStatusCode.NotFound, "not_in_catalog"), (no.Status, no.ErrorCode));
        }
        Assert.Equal(0, await h.Links.CountAsync("select count(*) from app_install_codes"));
        h.Docker.Reachable = false;
        Assert.Equal((HttpStatusCode.ServiceUnavailable, "install_off"), ((await CodeAsync(h, key)).Status, (await CodeAsync(h, key)).ErrorCode));          // the docker app does not answer
    }

    [Fact]
    public async Task A_bad_address_JulOS_own_one_the_AI_apps_the_docker_apps_and_a_taken_one_are_refused_by_the_stores_rules()
    {
        await using var h = await HostAsync();
        var key = await KeyAsync(h);
        foreach (var bad in new[] { "http://todo.example.com", "https://todo.example.com/path", "https://todo.example.com:8443", "https://localhost", "todo", "https://user@todo.example.com", "" })
            Assert.Equal("bad_origin", (await CodeAsync(h, key, origin: bad)).ErrorCode);
        Assert.Equal("bad_origin", (await SendAsync(h, HttpMethod.Post, Code, "{\"app\":\"todo\",\"origin\":5}", key)).ErrorCode);

        await h.Links.Centre.Data.ExecAsync("insert into instance_settings (key, value) values ('tools.ai_origin', to_jsonb('https://ai.example.com'::text))", CancellationToken.None);
        foreach (var own in new[] { OldInstall.IssuerAddress, StoreHost.DockerOrigin, "https://ai.example.com" })
        {
            foreach (var app in new[] { "todo", "ai" })          // not even the AI app takes the address of the AI app through this door: its code has no aihost
            {
                var no = await CodeAsync(h, key, app, own);
                Assert.Equal((HttpStatusCode.Conflict, "own_origin"), (no.Status, no.ErrorCode));
            }
        }

        await h.Links.ConnectAsync("signin,tools");          // https://todo.example.com is linked on the consent page
        var taken = await CodeAsync(h, key);
        Assert.Equal((HttpStatusCode.Conflict, "taken_origin"), (taken.Status, taken.ErrorCode));
        Assert.Equal(0, await h.Links.CountAsync("select count(*) from app_install_codes"));
    }

    // ---- the code and its rights ----

    [Fact]
    public async Task The_code_carries_the_plain_rights_and_the_strong_ones_come_back_as_pending_and_are_in_no_code()
    {
        await using var h = await HostAsync();
        h.Docker.Extras["todo"] = new() { ["hubScopes"] = new[] { "agent", "vault", "hosts", "notify", "aihost", "bogus" } };
        var answer = await CodeAsync(h, await KeyAsync(h));
        Assert.Equal(HttpStatusCode.OK, answer.Status);
        Assert.Equal(OldInstall.IssuerAddress, answer.Json.GetProperty("hub").GetString());
        Assert.Equal(JsonValueKind.Null, answer.Json.GetProperty("inner").ValueKind);          // no inner address set
        Assert.Equal(["agent", "hosts", "vault"], answer.Json.GetProperty("pending").EnumerateArray().Select(p => p.GetString()!).Order());
        var scopes = await h.Links.ScalarAsync<string[]>("select scopes from app_install_codes where hash = $1", LinkRules.Hash(CodeOf(answer)));
        Assert.Equal(["ai", "notify", "report", "signin", "tools"], scopes.Order());          // aihost is for the AI app alone (and pending there); bogus is dropped
        Assert.Equal(1, await h.Links.CountAsync("select count(*) from app_install_codes where hash = $1 and by_store and origin = 'https://todo.example.com' and signin_roles = 'admin,member' and issued_by is not null", LinkRules.Hash(CodeOf(answer))));

        // the app links itself with it: it holds the plain rights and nothing strong
        var (status, body) = await h.Links.InstallAsync(CodeOf(answer));
        Assert.Equal(HttpStatusCode.OK, status);
        Assert.Equal(["ai", "notify", "report", "signin", "tools"], body.GetProperty("scopes").EnumerateArray().Select(s => s.GetString()!).Order());
    }

    [Fact]
    public async Task The_AI_app_gets_aihost_only_as_pending_and_no_other_app_gets_it_at_all()
    {
        await using var h = await HostAsync();
        var key = await KeyAsync(h);
        var ai = await CodeAsync(h, key, "ai", "https://ai.example.com");
        Assert.Equal(["aihost"], ai.Json.GetProperty("pending").EnumerateArray().Select(p => p.GetString()));
        Assert.Equal(["notify", "report", "signin", "tools"], (await h.Links.ScalarAsync<string[]>("select scopes from app_install_codes where hash = $1", LinkRules.Hash(CodeOf(ai)))).Order());
        Assert.Equal(HttpStatusCode.OK, (await h.Links.InstallAsync(CodeOf(ai), "https://ai.example.com")).Status);
        Assert.Equal(0, await h.Links.CountAsync("select count(*) from instance_settings where key = 'tools.ai_origin'"));          // linked, but not THE AI app: that is the owner's tap
        h.Docker.Extras["notes"] = new() { ["hubScopes"] = new[] { "aihost" } };
        var notes = await CodeAsync(h, key, "notes", "https://notes.example.com");
        Assert.Empty(notes.Json.GetProperty("pending").EnumerateArray());
    }

    [Fact]
    public async Task A_code_works_once_and_a_newer_one_for_the_address_replaces_the_older()
    {
        await using var h = await HostAsync();
        var key = await KeyAsync(h);
        var first = CodeOf(await CodeAsync(h, key));
        var second = CodeOf(await CodeAsync(h, key));
        Assert.NotEqual(first, second);
        Assert.Equal(1, await h.Links.CountAsync("select count(*) from app_install_codes where origin = 'https://todo.example.com' and used_at is null"));          // one open code for the address
        Assert.NotEqual(HttpStatusCode.OK, (await h.Links.InstallAsync(first)).Status);          // the older one is gone
        Assert.Equal(HttpStatusCode.OK, (await h.Links.InstallAsync(second)).Status);
        // the same app installed through this door may get a new code (it renews the link); another app may not take its address
        var again = await CodeAsync(h, key);
        Assert.Equal(HttpStatusCode.OK, again.Status);
        Assert.Equal(1, await h.Links.CountAsync("select count(*) from app_install_codes where hash = $1 and replace", LinkRules.Hash(CodeOf(again))));
        Assert.Equal("taken_origin", (await CodeAsync(h, key, "notes")).ErrorCode);
        // once: showing the spent code again is no way in (the base takes back what it made)
        Assert.NotEqual(HttpStatusCode.OK, (await h.Links.InstallAsync(second)).Status);
    }

    [Fact]
    public async Task The_label_names_the_app_and_a_call_is_one_line_of_the_history_without_the_code()
    {
        await using var h = await HostAsync();
        var key = await KeyAsync(h);
        var made = await CodeAsync(h, key, extra: ",\"label\":\"My todo list\"");
        Assert.Equal("My todo list", await h.Links.ScalarAsync<string>("select name from app_install_codes where hash = $1", LinkRules.Hash(CodeOf(made))));
        Assert.Equal(HttpStatusCode.OK, (await CodeAsync(h, key, "ai", "https://ai.example.com")).Status);
        Assert.Equal((HttpStatusCode.NotFound, "not_in_catalog"), ((await CodeAsync(h, key, "nothing-like-it")).Status, "not_in_catalog"));
        var lines = await h.Links.Centre.Data.QueryAsync("select detail from account_audit where event = 'store.door.code' order by id", r => r.GetString(0), CancellationToken.None);
        Assert.Equal(3, lines.Count);          // one per call that passed the shape checks, the refusals too
        Assert.Contains(lines, l => l.Contains("app=todo origin=https://todo.example.com rights=ai,signin,tools,notify") || l.Contains("rights=signin,tools,notify,ai"));
        Assert.Contains(lines, l => l.Contains("refused=not_in_catalog"));
        var all = string.Join('\n', await h.Links.Centre.Data.QueryAsync("select coalesce(detail, '') || ' ' || event from account_audit", r => r.GetString(0), CancellationToken.None));
        Assert.DoesNotContain("jos_inst_", all);
        Assert.DoesNotContain(key, all);
    }

    [Fact]
    public async Task One_key_may_call_30_times_an_hour_and_the_31st_is_too_many()
    {
        await using var h = await HostAsync();
        var key = await KeyAsync(h);
        for (var i = 0; i < StorePaths.CodesPerHour; i++) Assert.Equal(HttpStatusCode.OK, (await CodeAsync(h, key)).Status);
        var no = await CodeAsync(h, key);
        Assert.Equal((HttpStatusCode.TooManyRequests, "too_many"), (no.Status, no.ErrorCode));
        var other = await KeyAsync(h, "https://elsewhere.example.com");          // another key, another count (it is no docker key here: only the count is by key, so use the same address after the first one ended)
        Assert.Equal(HttpStatusCode.Unauthorized, (await CodeAsync(h, other)).Status);
    }

    // ---- link-state ----

    [Fact]
    public async Task The_link_state_answers_only_for_a_link_this_keys_code_made_and_for_every_other_address_it_says_false()
    {
        await using var h = await HostAsync();
        var key = await KeyAsync(h);
        string Url(string o) => State + "?origin=" + o;
        var unknown = await SendAsync(h, HttpMethod.Get, Url("https://todo.example.com"), null, key);
        Assert.Equal(HttpStatusCode.OK, unknown.Status);
        Assert.False(unknown.Json.GetProperty("linked").GetBoolean());
        Assert.Empty(unknown.Json.GetProperty("scopes").EnumerateArray());

        // a link somebody else made (the consent page, no code of this key): false, and nothing said about it
        await h.Links.ConnectAsync("signin,tools");
        var foreign = await SendAsync(h, HttpMethod.Get, Url("https://todo.example.com"), null, key);
        Assert.False(foreign.Json.GetProperty("linked").GetBoolean());
        Assert.Equal(JsonValueKind.Null, foreign.Json.GetProperty("app").ValueKind);
        Assert.Empty(foreign.Json.GetProperty("scopes").EnumerateArray());
        // a store link made by ANOTHER key at another address: false too
        var other = await KeyAsync(h, "https://other.example.com");
        await h.Links.Centre.Data.ExecAsync("update connected_apps set scopes = array['install'] where origin = 'https://other.example.com'", CancellationToken.None);
        Assert.Equal(HttpStatusCode.Unauthorized, (await SendAsync(h, HttpMethod.Get, Url("https://todo.example.com"), null, other)).Status);          // that key is no docker key at all

        // a link this key's code made: linked, the app and its rights
        Assert.Equal(HttpStatusCode.OK, (await h.Links.InstallAsync(CodeOf(await CodeAsync(h, key, "notes", "https://notes.example.com")), "https://notes.example.com")).Status);
        var own = await SendAsync(h, HttpMethod.Get, Url("https://NOTES.example.com/"), null, key);
        Assert.True(own.Json.GetProperty("linked").GetBoolean());
        Assert.Equal("notes", own.Json.GetProperty("app").GetString());
        Assert.Equal(["ai", "notify", "report", "signin", "tools"], own.Json.GetProperty("scopes").EnumerateArray().Select(x => x.GetString()!).Order());

        await h.Links.Centre.Data.ExecAsync("update connected_apps set key_hash = null, revoked_at = now() where origin = 'https://notes.example.com'", CancellationToken.None);
        var ended = await SendAsync(h, HttpMethod.Get, Url("https://notes.example.com"), null, key);
        Assert.False(ended.Json.GetProperty("linked").GetBoolean());
        Assert.Equal(JsonValueKind.Null, ended.Json.GetProperty("app").ValueKind);

        Assert.Equal("bad_origin", (await SendAsync(h, HttpMethod.Get, State, null, key)).ErrorCode);
        Assert.Equal("bad_origin", (await SendAsync(h, HttpMethod.Get, Url("http://todo.example.com"), null, key)).ErrorCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await SendAsync(h, HttpMethod.Get, Url("https://todo.example.com"), null, null)).Status);
    }

    [Fact]
    public async Task The_link_state_is_limited_per_key_and_is_one_line_of_the_history_per_call()
    {
        await using var h = await HostAsync();
        var key = await KeyAsync(h);
        for (var i = 0; i < StorePaths.StatesPerHour; i++) Assert.Equal(HttpStatusCode.OK, (await SendAsync(h, HttpMethod.Get, State + "?origin=https://todo.example.com", null, key)).Status);
        var no = await SendAsync(h, HttpMethod.Get, State + "?origin=https://todo.example.com", null, key);
        Assert.Equal((HttpStatusCode.TooManyRequests, "too_many"), (no.Status, no.ErrorCode));
        Assert.Equal(StorePaths.StatesPerHour, await h.Links.CountAsync("select count(*) from account_audit where event = 'store.door.state' and detail like 'key=%origin=https://todo.example.com linked=no'"));
        Assert.Equal(0, await h.Links.CountAsync("select count(*) from account_audit where event = 'store.door.code'"));          // the two counts are apart
    }

    [Fact]
    public async Task Calls_in_parallel_cannot_pass_the_limit_of_the_code_together()
    {
        await using var h = await HostAsync();
        var key = await KeyAsync(h);
        // waves of 12 at once: the base lets 16 checks of one bucket run together and refuses the rest with 401, which is not what is tested here
        var all = new List<Answer>();
        for (var wave = 0; wave < 4; wave++) all.AddRange(await Task.WhenAll(Enumerable.Range(0, wave < 3 ? 12 : 6).Select(_ => CodeAsync(h, key))));
        Assert.Equal(StorePaths.CodesPerHour, all.Count(a => a.Status == HttpStatusCode.OK));          
        Assert.Equal(12, all.Count(a => a.Status == HttpStatusCode.TooManyRequests));
        Assert.Equal(StorePaths.CodesPerHour, await h.Links.CountAsync("select count(*) from account_audit where event = 'store.door.code'"));
    }

    [Fact]
    public async Task The_list_of_the_door_is_what_the_host_maps_under_the_prefix()
    {
        await using var h = await HostAsync();
        var mapped = h.Links.Centre.Kit.App.Services.GetRequiredService<EndpointDataSource>().Endpoints.OfType<RouteEndpoint>()
            .Where(e => e.RoutePattern.RawText is { } t && t.StartsWith(StorePaths.Prefix))
            .SelectMany(e => (e.Metadata.GetMetadata<HttpMethodMetadata>()?.HttpMethods ?? ["*"]).Select(m => (m, e.RoutePattern.RawText!))).OrderBy(d => d.Item2).ThenBy(d => d.m).ToList();
        Assert.Equal(StorePaths.RawDoors.Select(d => (d.Method, d.Path)).OrderBy(d => d.Path).ThenBy(d => d.Method).ToList(), mapped);
        Assert.All(StorePaths.RawDoors, d => Assert.Equal(Base.Web.DoorProof.Bearer, d.Proof));
    }

    // ---- the right install belongs to the docker app's address alone ----

    [Fact]
    public void The_right_install_is_cut_from_every_code_except_for_the_address_of_the_docker_app()
    {
        Assert.Equal(["signin"], LinkRules.Cap(["signin", "install"]));
        Assert.Equal(["signin"], LinkRules.Cap(["signin", "install"], true));
        Assert.Equal(["signin"], LinkRules.Cap(["signin", "install"], true, "https://todo.example.com", StoreHost.DockerOrigin));
        Assert.Equal(["signin", "install"], LinkRules.Cap(["install", "signin"], true, "https://docker.example.com", StoreHost.DockerOrigin));
        Assert.Equal(["signin"], LinkRules.Cap(["install", "signin"], true, "https://docker.example.com", null));          // no docker app set: nobody
        Assert.DoesNotContain(LinkRules.Install, LinkRules.Offered);
        Assert.DoesNotContain(LinkRules.Install, StoreRules.RightsFor("docker-app", true, ["install", "vault"]));          // the store never gives it
        Assert.DoesNotContain(LinkRules.Install, LinkRules.CleanInstall(StoreRules.CodeFor("todo", "Todo", "https://todo.example.com", true, ["install"]), new Base.Core.Validator(), true, StoreHost.DockerOrigin).Scopes);
    }

    [Fact]
    public async Task A_code_with_install_for_any_other_address_is_refused_at_the_exchange_and_for_the_docker_address_it_makes_the_key()
    {
        await using var h = await HostAsync();
        var issuer = await h.Links.StoreAppAsync();
        // rows as only a fault or an attacker with the database could write (the form never makes them)
        var other = await h.Links.StoreCodeAsync(issuer, false, "https://todo.example.com", "tools,install");
        var (status, _) = await h.Links.InstallAsync(other);
        Assert.NotEqual(HttpStatusCode.OK, status);
        Assert.Equal(0, await h.Links.CountAsync("select count(*) from connected_apps where origin = 'https://todo.example.com'"));
        var own = await h.Links.StoreCodeAsync(issuer, false, StoreHost.DockerOrigin, "tools,install");
        Assert.Equal(HttpStatusCode.OK, (await h.Links.InstallAsync(own, StoreHost.DockerOrigin)).Status);
        Assert.Equal(1, await h.Links.CountAsync("select count(*) from connected_apps where origin = $1 and 'install' = any(scopes)", StoreHost.DockerOrigin));
    }

    [Fact]
    public async Task The_consent_page_gives_install_to_the_docker_address_alone()
    {
        await using var h = await HostAsync();
        // any other address: the owner may tick it, the grant is undone and no key is made
        var p = LinksHost.Pkce.New();
        var url = LinksHost.ConnectUrl(p, "tools,install");
        var (_, code) = await h.Links.AllowAsync(url, h.Owner, OldInstall.OwnerId, "tools", "install");
        Assert.NotNull(code);
        Assert.NotEqual(HttpStatusCode.OK, (await h.Links.ExchangeAsync(code!, p)).Status);
        Assert.Equal(0, await h.Links.CountAsync("select count(*) from connected_apps where origin = $1", LinksHost.TodoOrigin));

        // the docker app's own address: the same way makes the key with the right
        var q = LinksHost.Pkce.New();
        var ret = StoreHost.DockerOrigin + "/connect/back";
        var dockerUrl = LinksHost.ConnectUrl(q, "tools,install", app: "Docker", ret: ret, clientId: "docker-app", signin: false);
        var (_, dockerCode) = await h.Links.AllowAsync(dockerUrl, h.Owner, OldInstall.OwnerId, "tools", "install");
        Assert.NotNull(dockerCode);
        var (status, body) = await h.Links.ExchangeAsync(dockerCode!, q, ret);
        Assert.Equal(HttpStatusCode.OK, status);
        var key = body.GetProperty("key").GetString()!;
        Assert.Equal(HttpStatusCode.OK, (await CodeAsync(h, key)).Status);          // and that key opens the door
        // text of the consent page: the right is shown with its own strong words
        Assert.Contains("docker app", (await h.Links.GetAsync(LinksHost.ConnectUrl(LinksHost.Pkce.New(), "tools,install", app: "Docker", ret: ret, clientId: "docker-app", signin: false), h.Owner)).Html);
    }

    // ---- the owner's tap on Grant (pending strong rights) ----

    private static int FormCount(string html, string action) => System.Text.RegularExpressions.Regex.Matches(html, "action=\"" + System.Text.RegularExpressions.Regex.Escape(action) + "\"").Count;

    [Fact]
    public async Task One_tap_on_Grant_adds_the_strong_rights_the_app_declares_to_its_live_link_with_the_same_key_and_a_member_gets_403()
    {
        await using var h = await HostAsync();
        h.Docker.Installed.Add("todo");
        h.Docker.Addresses["todo"] = "https://todo.example.com";
        h.Docker.Extras["todo"] = new() { ["hubScopes"] = new[] { "vault", "agent" } };
        var door = await KeyAsync(h);
        Assert.Equal(HttpStatusCode.OK, (await h.Links.InstallAsync(CodeOf(await CodeAsync(h, door)))).Status);
        var before = await h.Links.ScalarAsync<string>("select key_hash from connected_apps where origin = 'https://todo.example.com'");

        Assert.Contains("Rights missing", (await h.GetAsync("/store")).Html);          // the list marks it, the tap is on the app's page
        var tiles = (await h.GetAsync("/store/todo/install")).Html;
        Assert.Equal(1, FormCount(tiles, "/store/todo/grant"));
        Assert.Contains("Not given yet:", tiles);
        Assert.Contains(">Vault<", tiles);
        Assert.Contains(">Agents<", tiles);

        var member = await h.Links.PostAsync("/store/todo/grant", h.Member, OldInstall.MemberId);
        Assert.Equal(HttpStatusCode.Forbidden, member.Status);
        Assert.Equal(HttpStatusCode.Forbidden, (await h.GetAsync("/store/todo/grant", h.Member)).Status);
        Assert.False(await h.Links.ScalarAsync<bool>("select 'vault' = any(scopes) from connected_apps where origin = 'https://todo.example.com'"));

        var (answer, _) = await h.TapAsync("/store/todo/grant", from: "/store/todo/install");          // no "Really?", no address, no rights in the post: the page's own form
        Assert.Equal(HttpStatusCode.SeeOther, answer.Status);
        Assert.Equal(["agent", "ai", "notify", "report", "signin", "tools", "vault"], (await h.Links.ScalarAsync<string[]>("select scopes from connected_apps where origin = 'https://todo.example.com'")).Order());
        Assert.Equal(before, await h.Links.ScalarAsync<string>("select key_hash from connected_apps where origin = 'https://todo.example.com'"));          // the key stays
        Assert.Equal(1, await h.Links.CountAsync("select count(*) from account_audit where event = 'store.grant' and detail like '%todo%rights=vault,agent%'"));
        Assert.Equal(0, FormCount((await h.GetAsync("/store/todo/install")).Html, "/store/todo/grant"));          // nothing is missing now
    }

    [Fact]
    public async Task The_right_google_is_strong_so_the_door_leaves_it_pending_and_the_tap_on_Grant_adds_it_with_the_same_key()
    {
        Assert.True(StoreRules.IsStrong("google"));
        var (granted, pending) = StoreRules.DoorRights("todo", aiOn: false, declared: ["google", "notify"]);
        Assert.DoesNotContain("google", granted);
        Assert.Equal(["google"], pending);
        Assert.Equal(["google"], StoreRules.Missing("todo", ["google"], ["signin", "tools", "notify", "report"]));
        Assert.Empty(StoreRules.Missing("todo", ["google"], ["google"]));

        await using var h = await HostAsync();
        h.Docker.Installed.Add("todo");
        h.Docker.Addresses["todo"] = "https://todo.example.com";
        h.Docker.Extras["todo"] = new() { ["hubScopes"] = new[] { "google" } };
        var answer = await CodeAsync(h, await KeyAsync(h));
        Assert.Equal(["google"], answer.Json.GetProperty("pending").EnumerateArray().Select(p => p.GetString()!));
        Assert.DoesNotContain("google", await h.Links.ScalarAsync<string[]>("select scopes from app_install_codes where hash = $1", LinkRules.Hash(CodeOf(answer))));          // no code carries it
        Assert.Equal(HttpStatusCode.OK, (await h.Links.InstallAsync(CodeOf(answer))).Status);
        var before = await h.Links.ScalarAsync<string>("select key_hash from connected_apps where origin = 'https://todo.example.com'");
        Assert.False(await h.Links.ScalarAsync<bool>("select 'google' = any(scopes) from connected_apps where origin = 'https://todo.example.com'"));

        Assert.Contains("Rights missing", (await h.GetAsync("/store")).Html);          // the list marks it, the tap is on the app's page
        var tiles = (await h.GetAsync("/store/todo/install")).Html;
        Assert.Equal(1, FormCount(tiles, "/store/todo/grant"));
        Assert.Contains(">Google client<", tiles);
        Assert.Equal(HttpStatusCode.SeeOther, (await h.TapAsync("/store/todo/grant", from: "/store/todo/install")).Answer.Status);
        Assert.True(await h.Links.ScalarAsync<bool>("select 'google' = any(scopes) from connected_apps where origin = 'https://todo.example.com'"));
        Assert.Equal(before, await h.Links.ScalarAsync<string>("select key_hash from connected_apps where origin = 'https://todo.example.com'"));
        Assert.Equal(1, await h.Links.CountAsync("select count(*) from account_audit where event = 'store.grant' and detail like '%todo%rights=google%'"));
    }

    [Fact]
    public async Task Grant_adds_only_what_the_catalog_declares_and_an_app_with_no_live_link_is_refused()
    {
        await using var h = await HostAsync();
        h.Docker.Installed.UnionWith(["todo", "notes"]);
        h.Docker.Addresses["todo"] = "https://todo.example.com";
        h.Docker.Addresses["notes"] = "https://notes.example.com";
        h.Docker.Extras["todo"] = new() { ["hubScopes"] = new[] { "vault" } };
        Assert.Equal(HttpStatusCode.OK, (await h.Links.InstallAsync(CodeOf(await CodeAsync(h, await KeyAsync(h))))).Status);
        // a field of the post names nothing: the service takes the app and nothing else
        var posted = await h.PostAsync("/store/todo/grant", ("scope", "hosts"), ("scopes", "agent,hosts"));
        Assert.Equal(HttpStatusCode.SeeOther, posted.Status);
        Assert.Equal(["ai", "notify", "report", "signin", "tools", "vault"], (await h.Links.ScalarAsync<string[]>("select scopes from connected_apps where origin = 'https://todo.example.com'")).Order());
        // notes has no link
        var none = await h.PostAsync("/store/notes/grant");
        Assert.Equal(HttpStatusCode.UnprocessableEntity, none.Status);
        Assert.Equal(0, await h.Links.CountAsync("select count(*) from account_audit where event = 'store.grant' and detail like 'notes%'"));
    }

    [Fact]
    public async Task Granting_aihost_to_the_AI_app_makes_it_the_AI_app_and_the_rights_follow_the_stack_address_when_two_links_exist()
    {
        await using var h = await HostAsync();
        h.Docker.Installed.Add("ai");
        h.Docker.SystemApps.Add("ai");
        h.Docker.Addresses["ai"] = "https://ai.example.com";
        Assert.Equal(HttpStatusCode.OK, (await h.Links.InstallAsync(CodeOf(await CodeAsync(h, await KeyAsync(h), "ai", "https://ai.example.com")), "https://ai.example.com")).Status);
        Assert.Equal(0, await h.Links.CountAsync("select count(*) from instance_settings where key = 'tools.ai_origin'"));
        Assert.Contains("Rights missing", (await h.GetAsync("/store")).Html);          // the list marks it, the tap is on the app's page
        var tiles = (await h.GetAsync("/store/ai/install")).Html;
        Assert.Equal(1, FormCount(tiles, "/store/ai/grant"));
        Assert.Contains("AI app role", tiles);

        Assert.Equal(HttpStatusCode.SeeOther, (await h.TapAsync("/store/ai/grant", from: "/store/ai/install")).Answer.Status);
        Assert.Equal(["aihost", "notify", "report", "signin", "tools"], (await h.Links.ScalarAsync<string[]>("select scopes from connected_apps where origin = 'https://ai.example.com'")).Order());
        Assert.Equal("https://ai.example.com", await h.Links.ScalarAsync<string>("select value #>> '{}' from instance_settings where key = 'tools.ai_origin'"));
        Assert.Equal(1, await h.Links.CountAsync("select count(*) from account_audit where event = 'tools.ai_origin' and detail like '%by the owner''s grant in the store%'"));
        Assert.Equal(0, FormCount((await h.GetAsync("/store/ai/install")).Html, "/store/ai/grant"));
    }

    [Fact]
    public async Task The_missing_strong_rights_are_the_declared_strong_ones_the_link_does_not_hold_in_the_declared_order()
    {
        Assert.Equal(["agent", "vault"], StoreRules.Missing("todo", ["agent", "vault", "ai", "bogus"], ["signin"]));
        Assert.Equal(["vault"], StoreRules.Missing("todo", ["agent", "vault"], ["agent"]));
        Assert.Empty(StoreRules.Missing("todo", ["agent"], ["agent", "tools"]));
        Assert.Empty(StoreRules.Missing("todo", null, []));
        Assert.Equal(["aihost"], StoreRules.Missing("ai", null, ["signin"]));          // the AI app's own role is always declared
        Assert.Empty(StoreRules.Missing("todo", ["aihost"], []));          // for any other app it is not
        var (granted, pending) = StoreRules.DoorRights("ai", true, ["vault"]);
        Assert.Equal(["signin", "tools", "notify", "report"], granted);
        Assert.Equal(["aihost", "vault"], pending.Order());
    }

    // ---- a planted link never gets a strong right (review M1) ----

    [Fact]
    public async Task A_link_planted_through_the_door_at_another_address_than_the_stack_gets_no_Grant_and_no_tap_works()
    {
        await using var h = await HostAsync();
        h.Docker.Installed.Add("ai");
        h.Docker.SystemApps.Add("ai");
        var key = await KeyAsync(h);
        // a link at an address that is not (any more) where the stack runs: the code was made while the catalog named that address, then the catalog says nothing about where the stack runs
        Assert.Equal(HttpStatusCode.OK, (await h.Links.InstallAsync(CodeOf(await CodeAsync(h, key, "ai", "https://x.attacker.example")), "https://x.attacker.example")).Status);
        h.Docker.Addresses.Remove("ai");
        Assert.Equal(0, FormCount((await h.GetAsync("/store/ai/install")).Html, "/store/ai/grant"));          // no stack address: no tap
        var none = await h.PostAsync("/store/ai/grant");
        Assert.NotEqual(HttpStatusCode.SeeOther, none.Status);
        // and the stack at its own address does not make the planted link the one to widen
        h.Docker.Addresses["ai"] = "https://ai.example.com";
        Assert.Equal(0, FormCount((await h.GetAsync("/store/ai/install")).Html, "/store/ai/grant"));
        Assert.NotEqual(HttpStatusCode.SeeOther, (await h.PostAsync("/store/ai/grant")).Status);
        Assert.Equal(["notify", "report", "signin", "tools"], (await h.Links.ScalarAsync<string[]>("select scopes from connected_apps where origin = 'https://x.attacker.example'")).Order());
        Assert.Equal(0, await h.Links.CountAsync("select count(*) from instance_settings where key = 'tools.ai_origin'"));
        Assert.Equal(0, await h.Links.CountAsync("select count(*) from account_audit where event = 'store.grant'"));
    }

    [Fact]
    public async Task A_link_the_store_did_not_make_is_no_link_for_a_strong_grant_even_at_the_stack_address()
    {
        await using var h = await HostAsync();
        h.Docker.Installed.Add("todo");
        h.Docker.Addresses["todo"] = "https://todo.example.com";
        h.Docker.Extras["todo"] = new() { ["hubScopes"] = new[] { "vault" } };
        await h.Links.ConnectAsync("signin,tools");          // linked on the consent page: not by the store
        Assert.Equal(0, await h.Links.CountAsync("select count(*) from app_links where by_store"));
        Assert.Equal(0, FormCount((await h.GetAsync("/store/todo/install")).Html, "/store/todo/grant"));
        Assert.NotEqual(HttpStatusCode.SeeOther, (await h.PostAsync("/store/todo/grant")).Status);
        Assert.False(await h.Links.ScalarAsync<bool>("select 'vault' = any(scopes) from connected_apps where origin = 'https://todo.example.com'"));
    }

    // ---- the system apps Caddy and the docker app, linked on the consent page (decision 138) ----

    /// <summary>A link on the consent page (not the store) that names the app by its id, at the origin of the made-up Todo app.</summary>
    private static async Task ConsentAsync(StoreHost h, string app, string want)
    {
        var p = LinksHost.Pkce.New();
        var url = LinksHost.ConnectUrl(p, want, app, clientId: app);
        Assert.Equal(HttpStatusCode.OK, (await h.Links.GetAsync(url, h.Links.Owner)).Status);
        var (_, code) = await h.Links.AllowAsync(url, h.Links.Owner, OldInstall.OwnerId, want.Split(','));
        Assert.True(code is not null);
        Assert.Equal(HttpStatusCode.OK, (await h.Links.ExchangeAsync(code!, p)).Status);
    }

    private static Task<string[]> ScopesAsync(StoreHost h) => h.Links.ScalarAsync<string[]>("select scopes from connected_apps where origin = 'https://todo.example.com'");

    private static void SystemApp(StoreHost h, string app, string? address)
    {
        h.Docker.Catalog.Add((app, app, "1.0.0", false, "home", 0, null));
        h.Docker.Installed.Add(app);
        h.Docker.SystemApps.Add(app);
        if (address is not null) h.Docker.Addresses[app] = address;
    }

    [Theory]
    [InlineData("caddy")]
    [InlineData("docker-app")]
    public async Task One_tap_gives_a_system_app_linked_on_the_consent_page_the_plain_rights_it_declares_at_the_address_of_the_catalog(string app)
    {
        await using var h = await HostAsync();
        SystemApp(h, app, "https://todo.example.com");
        h.Docker.Extras[app] = new() { ["hubScopes"] = new[] { "tools" } };
        await ConsentAsync(h, app, "signin,notify");
        Assert.Equal(0, await h.Links.CountAsync("select count(*) from app_links where by_store"));
        Assert.Equal(1, FormCount((await h.GetAsync("/store/" + app + "/install")).Html, "/store/" + app + "/grant"));
        Assert.Equal(HttpStatusCode.Forbidden, (await h.Links.PostAsync("/store/" + app + "/grant", h.Member, OldInstall.MemberId)).Status);
        Assert.Equal(["notify", "signin"], (await ScopesAsync(h)).Order());          // a member's tap changed nothing

        Assert.Equal(HttpStatusCode.SeeOther, (await h.TapAsync("/store/" + app + "/grant", from: "/store/" + app + "/install")).Answer.Status);
        var after = await ScopesAsync(h);
        Assert.Contains("tools", after);
        Assert.DoesNotContain(after, x => StoreRules.IsStrong(x));          // plain rights only: the catalog declared no strong one
        Assert.Equal(1, await h.Links.CountAsync($"select count(*) from account_audit where event = 'store.grant' and detail like '{app} (%rights=%tools%'"));
        Assert.Equal(0, FormCount((await h.GetAsync("/store/" + app + "/install")).Html, "/store/" + app + "/grant"));
    }

    /// <summary>Moves the consent link of the made-up app to another address (the address of a system app on the live install).</summary>
    private static async Task MoveLinkAsync(StoreHost h, string origin)
    {
        await h.Links.Centre.Data.ExecAsync("update connected_apps set origin = $1 where origin = $2", CancellationToken.None, origin, LinksHost.TodoOrigin);
        await h.Links.Centre.Data.ExecAsync("update app_links set origin = $1 where origin = $2", CancellationToken.None, origin, LinksHost.TodoOrigin);
    }

    [Fact]
    public async Task Caddy_with_no_address_in_the_catalog_is_granted_at_its_one_link_whose_first_label_is_caddy_and_never_at_another()
    {
        await using var h = await HostAsync();
        SystemApp(h, "caddy", null);
        await ConsentAsync(h, "caddy", "signin,notify");
        Assert.Equal(0, FormCount((await h.GetAsync("/store/caddy/install")).Html, "/store/caddy/grant"));          // the link's first label is "todo": no tap
        Assert.NotEqual(HttpStatusCode.SeeOther, (await h.PostAsync("/store/caddy/grant")).Status);
        Assert.Equal(["notify", "signin"], (await ScopesAsync(h)).Order());
        await MoveLinkAsync(h, "https://caddy.example.com");
        Assert.Equal(1, FormCount((await h.GetAsync("/store/caddy/install")).Html, "/store/caddy/grant"));
        Assert.Equal(HttpStatusCode.SeeOther, (await h.TapAsync("/store/caddy/grant", from: "/store/caddy/install")).Answer.Status);
        var scopes = await h.Links.ScalarAsync<string[]>("select scopes from connected_apps where origin = 'https://caddy.example.com'");
        Assert.Contains("tools", scopes);
    }

    [Fact]
    public async Task The_docker_app_missing_from_the_catalog_is_granted_at_the_setting_store_dockerapp_origin()
    {
        await using var h = await HostAsync();
        // no catalog entry at all for docker-app
        await KeyAsync(h);          // the live link of the docker app's own door at that address (the right "install")
        await h.Links.Centre.Data.ExecAsync("insert into app_links (connected_app_id, app_id, origin) select id, 'docker', origin from connected_apps where origin = $1 and key_hash is not null", CancellationToken.None, StoreHost.DockerOrigin);
        Assert.Equal(0, FormCount((await h.GetAsync("/store/docker-app/install")).Html, "/store/docker-app/grant"));          // no tile
        var page = await h.GetAsync("/store/docker-app/grant");
        Assert.Equal(HttpStatusCode.OK, page.Status);
        Assert.Equal(1, FormCount(page.Html, "/store/docker-app/grant"));          // the page has the tap itself: the docker app has no tile
        Assert.Equal(HttpStatusCode.SeeOther, (await h.PostAsync("/store/docker-app/grant")).Status);
        var scopes = await h.Links.ScalarAsync<string[]>("select scopes from connected_apps where origin = '" + StoreHost.DockerOrigin + "' and key_hash is not null");
        Assert.Contains("tools", scopes);
        Assert.Contains("install", scopes);
    }

    [Fact]
    public async Task The_docker_app_with_no_address_in_the_catalog_is_granted_at_the_setting_store_dockerapp_origin()
    {
        await using var h = await HostAsync();
        SystemApp(h, "docker-app", null);
        await KeyAsync(h);
        await h.Links.Centre.Data.ExecAsync("insert into app_links (connected_app_id, app_id, origin) select id, 'docker-app', origin from connected_apps where origin = $1 and key_hash is not null", CancellationToken.None, StoreHost.DockerOrigin);
        Assert.Equal(1, FormCount((await h.GetAsync("/store/docker-app/install")).Html, "/store/docker-app/grant"));
        Assert.Equal(HttpStatusCode.SeeOther, (await h.TapAsync("/store/docker-app/grant", from: "/store/docker-app/install")).Answer.Status);
        var scopes = await h.Links.ScalarAsync<string[]>("select scopes from connected_apps where origin = '" + StoreHost.DockerOrigin + "' and key_hash is not null");
        Assert.Contains("tools", scopes);
        Assert.Contains("install", scopes);          // nothing taken away
    }

    [Theory]
    [InlineData("caddy")]
    [InlineData("docker-app")]
    public async Task A_system_app_linked_at_another_address_than_the_catalog_names_is_refused_and_a_strong_right_the_catalog_does_not_declare_is_never_added(string app)
    {
        await using var h = await HostAsync();
        SystemApp(h, app, "https://other.example.com");
        h.Docker.Extras[app] = new() { ["hubScopes"] = new[] { "tools" } };
        await ConsentAsync(h, app, "signin,notify");
        Assert.Equal(0, FormCount((await h.GetAsync("/store/" + app + "/install")).Html, "/store/" + app + "/grant"));
        var refused = await h.PostAsync("/store/" + app + "/grant");
        Assert.NotEqual(HttpStatusCode.SeeOther, refused.Status);
        Assert.Equal(["notify", "signin"], (await ScopesAsync(h)).Order());
        Assert.Equal(0, await h.Links.CountAsync("select count(*) from account_audit where event = 'store.grant'"));

        h.Docker.Addresses[app] = "https://todo.example.com";          // the stack is at the link now: the tap works, and gives no strong right
        Assert.Equal(HttpStatusCode.SeeOther, (await h.PostAsync("/store/" + app + "/grant", ("scopes", "vault,agent,hosts"))).Status);
        var after = await ScopesAsync(h);
        Assert.Contains("tools", after);
        Assert.DoesNotContain(after, x => StoreRules.IsStrong(x));
    }

    [Fact]
    public async Task An_app_that_is_not_a_system_app_linked_by_hand_is_still_refused_even_for_a_plain_right()
    {
        await using var h = await HostAsync();
        h.Docker.Installed.Add("todo");
        h.Docker.Addresses["todo"] = "https://todo.example.com";
        await ConsentAsync(h, "todo", "signin,notify");
        Assert.Equal(0, FormCount((await h.GetAsync("/store/todo/install")).Html, "/store/todo/grant"));
        Assert.NotEqual(HttpStatusCode.SeeOther, (await h.PostAsync("/store/todo/grant")).Status);
        Assert.Equal(["notify", "signin"], (await ScopesAsync(h)).Order());
        Assert.Empty(StoreRules.Missing("todo", ["tools"], ["signin"]));          // for another app the rule is the strong ones only
        Assert.Equal(["tools", "report"], StoreRules.Missing("caddy", ["tools"], ["signin", "notify"]));
        Assert.Empty(StoreRules.Missing("julos", null, []));          // JulOS itself is not covered
    }

    [Fact]
    public async Task The_door_makes_a_code_only_for_the_address_the_stack_runs_at_and_refuses_another_address_and_a_catalog_with_none_and_the_words_exist()
    {
        await using var h = await HostAsync();
        var key = await KeyAsync(h);
        // the catalog says no address (the app is not installed, or has no route): no code, whatever the address
        var none = await CodeAsync(h, key, "todo", "https://todo.example.com", stackAddress: false);
        Assert.Equal((HttpStatusCode.Conflict, "not_stack_address"), (none.Status, none.ErrorCode));
        h.Docker.Installed.Add("todo");          // installed, but still no address of its own
        Assert.Equal("not_stack_address", (await CodeAsync(h, key, "todo", "https://todo.example.com", stackAddress: false)).ErrorCode);
        // the stack runs at todo.example.com: another address (a planted one, a sibling, another scheme of spelling) gets none
        h.Docker.Addresses["todo"] = "https://todo.example.com";
        foreach (var other in new[] { "https://x.attacker.example", "https://todo-2.example.com", "https://sub.todo.example.com", "https://todo.example.org" })
        {
            var no = await CodeAsync(h, key, "todo", other, stackAddress: false);
            Assert.Equal((HttpStatusCode.Conflict, "not_stack_address"), (no.Status, no.ErrorCode));
        }
        Assert.Equal(0, await h.Links.CountAsync("select count(*) from app_install_codes"));          // nothing was made for any of them
        // the stack address works, and the same app at a new address after the stack moved
        var ok = await CodeAsync(h, key, "todo", "https://todo.example.com", stackAddress: false);
        Assert.Equal(HttpStatusCode.OK, ok.Status);
        Assert.Equal(HttpStatusCode.OK, (await h.Links.InstallAsync(CodeOf(ok), "https://todo.example.com")).Status);
        Assert.Equal("not_stack_address", (await CodeAsync(h, key, "todo", "https://x.attacker.example", stackAddress: false)).ErrorCode);          // a live link of the app does not open another address
        h.Docker.Addresses["todo"] = "https://todo-2.example.com";
        Assert.Equal("not_stack_address", (await CodeAsync(h, key, "todo", "https://todo.example.com", stackAddress: false)).ErrorCode);          // the old address is not the stack's any more
        Assert.Equal(HttpStatusCode.OK, (await CodeAsync(h, key, "todo", "https://todo-2.example.com", stackAddress: false)).Status);
        // the refusal is a line of the history, the address is named and no code
        Assert.True(await h.Links.CountAsync("select count(*) from account_audit where event = 'store.door.code' and detail like '%refused=not_stack_address%'") >= 3);
        var texts = Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", "..", "src", "JulOS", "Texts");
        foreach (var code in new[] { "no_stack_address", "not_stack_address" })
        {
            Assert.Contains(code, StoreRules.KnownCodes);
            foreach (var lang in new[] { "en", "de" })
                Assert.Contains(File.ReadAllLines(Path.Combine(texts, lang + ".txt")), l => l.StartsWith("err.store." + code + " = ", StringComparison.Ordinal) && l.Length > 30);
        }
        Assert.DoesNotContain("app_linked_elsewhere", StoreRules.KnownCodes);
    }

    [Fact]
    public async Task The_base_declared_scopes_of_JulOS_are_the_strong_rights_the_catalog_declares_for_a_store_link_at_the_stack_address_and_nothing_else()
    {
        await using var h = await HostAsync();
        var declared = h.Links.Centre.Kit.App.Services.GetRequiredService<Base.Accounts.IDeclaredScopes>();
        h.Docker.Installed.Add("todo");
        h.Docker.Extras["todo"] = new() { ["hubScopes"] = new[] { "vault", "tools" } };          // hosts and agent are offered by JulOS but this app does not declare them
        Assert.Empty(await declared.ForAsync("https://todo.example.com", default));          // not linked yet
        Assert.Equal(HttpStatusCode.OK, (await h.Links.InstallAsync(CodeOf(await CodeAsync(h, await KeyAsync(h))))).Status);
        h.Docker.Addresses.Remove("todo");          // the code was made while the stack ran here; now the catalog says nothing
        Assert.Empty(await declared.ForAsync("https://todo.example.com", default));          // no stack address
        h.Docker.Addresses["todo"] = "https://todo.example.com";
        Assert.Equal(["vault"], await declared.ForAsync("https://todo.example.com", default));
        Assert.Equal(["vault"], await declared.ForAsync("https://TODO.example.com", default));
        Assert.Empty(await declared.ForAsync("https://x.attacker.example", default));
        h.Docker.Addresses["todo"] = "https://todo-2.example.com";
        Assert.Empty(await declared.ForAsync("https://todo.example.com", default));          // the stack runs elsewhere now
        // a right the catalog does not declare is not added by the tap, though JulOS offers it
        h.Docker.Addresses["todo"] = "https://todo.example.com";
        await h.PostAsync("/store/todo/grant", ("scope", "hosts"));
        var scopes = await h.Links.ScalarAsync<string[]>("select scopes from connected_apps where origin = 'https://todo.example.com'");
        Assert.Contains("vault", scopes);
        Assert.DoesNotContain("hosts", scopes);
        Assert.DoesNotContain("agent", scopes);
        Assert.Equal(1, await h.Links.CountAsync("select count(*) from account_audit where event = 'connect.widen'"));          // the base wrote the change and its line
    }
}

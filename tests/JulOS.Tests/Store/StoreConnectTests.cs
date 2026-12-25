using System.Net;
using Base.Data;
using System.Text.Json;
using JulOS.Links;
using JulOS.Store;
using JulOS.Tests.Import;
using JulOS.Tests.Links;

namespace JulOS.Tests.Store;

/// <summary>
/// Connect, Install of a system app, a leftover, the rights an install gives and Open for an app the store did not install (decision 117, docs/STORE-LINK.md): against the stand-in of the docker app, which follows the contract of <c>hubScopes</c>, <c>leftover</c> and
/// <c>connect: true</c>. Every origin, key and code here is made up (SEC-06).
/// </summary>
public class StoreConnectTests
{
    private const string Todo = "/store/todo/install", TodoConnect = "/store/todo/connect";

    private static IReadOnlyList<string> Scopes(string json) => DockerSession.HubScopes(JsonDocument.Parse(json).RootElement);

    // ---- the contract: hubScopes is read tolerantly ----

    [Fact]
    public void The_declared_hub_rights_are_read_tolerantly()
    {
        Assert.Equal(["vault", "agent"], Scopes("""{"hubScopes":["vault","agent"]}"""));
        Assert.Equal(["vault"], Scopes("""{"hubScopes":["vault","vault"]}"""));                       // once each
        Assert.Equal(["vault"], Scopes("""{"hubScopes":["vault","Not Ok","a","x1",5,null,"waytoolongforascopename"]}"""));          // an item of the wrong type or form is left out, the rest stays
        Assert.Empty(Scopes("""{"hubScopes":["aa","bb","cc","dd","ee","ff","gg","hh","ii"]}"""));       // 9 items: a wrong list, none is read
        Assert.Equal(8, Scopes("""{"hubScopes":["aa","bb","cc","dd","ee","ff","gg","hh"]}""").Count);
        Assert.Empty(Scopes("""{"hubScopes":"vault"}"""));                                             // not an array
        Assert.Empty(Scopes("""{"hubScopes":{"vault":true}}"""));
        Assert.Empty(Scopes("""{"id":"todo"}"""));                                                      // absent
    }

    [Fact]
    public async Task A_wrong_hubScopes_or_leftover_of_the_docker_app_never_fails_the_store()
    {
        await using var h = await StoreHost.StartAsync();
        h.Docker.Extras["todo"] = new() { ["hubScopes"] = 5, ["leftover"] = "yes" };
        h.Docker.Extras["notes"] = new() { ["hubScopes"] = new[] { "vault", "BAD" } };
        var page = await h.GetAsync("/store");
        Assert.Equal(HttpStatusCode.OK, page.Status);
        Assert.Contains("Todo", page.Html);
        Assert.Contains("Notes", page.Html);
    }

    // ---- Linked: the live link of the app, whoever made it ----

    [Fact]
    public async Task An_app_the_store_did_not_install_is_linked_when_a_live_link_names_it()
    {
        await using var h = await StoreHost.StartAsync();
        h.Docker.Installed.Add("todo");
        const string key = "action=\"/store/todo/connect\"";
        Assert.Contains(key, (await h.GetAsync("/store")).Html);          // installed, nothing links it: the one key is Connect
        await h.Links.ConnectAsync("signin,tools");          // on the consent page: app id "todo", https://todo.example.com
        Assert.Equal(0, await h.Links.CountAsync("select count(*) from store_installs"));
        Assert.DoesNotContain(key, (await h.GetAsync("/store")).Html);
        await h.Links.Centre.Data.ExecAsync("update connected_apps set key_hash = null, revoked_at = now() where origin = 'https://todo.example.com'", CancellationToken.None);
        Assert.Contains(key, (await h.GetAsync("/store")).Html);          // the link ended
    }

    // ---- the rights an install or a connect gives (decision 117) ----

    [Fact]
    public void The_code_carries_what_the_app_declares_cut_to_what_JulOS_offers_a_store_code()
    {
        string[] Rights(string app, bool aiOn, params string[] declared) => [.. StoreRules.CodeFor(app, "App", "https://" + app + ".example.com", aiOn, declared).Scopes];
        Assert.Equal(["signin", "tools", "notify", "report", "ai"], Rights("todo", true));                                                  // nothing declared: as before
        Assert.Equal(["signin", "tools", "notify", "report", "ai", "agent", "vault"], Rights("todo", true, "agent", "vault"));              // a strong one declared is kept
        Assert.Equal(["signin", "tools", "notify", "report", "vault"], Rights("todo", false, "vault", "ai"));                              // no AI app connected: no entry can be made, so "ai" goes
        Assert.Equal(["signin", "tools", "notify", "report", "hosts"], Rights("todo", false, "hosts", "nonsense", "root", "signin"));        // an unknown word is dropped, a right twice stays once
        Assert.Equal(["signin", "tools", "notify", "report", "ai"], Rights("todo", true, "aihost"));                                         // aihost belongs to the AI app alone
        Assert.Equal(["signin", "tools", "notify", "report", "aihost", "vault"], Rights("ai", true, "ai", "aihost", "vault"));               // the AI app: never "ai" (no entry at itself), aihost as always
        Assert.True(StoreRules.IsStrong("agent") && StoreRules.IsStrong("hosts") && StoreRules.IsStrong("vault") && StoreRules.IsStrong("aihost") && StoreRules.IsStrong("google"));
        Assert.False(StoreRules.IsStrong("tools") || StoreRules.IsStrong("signin") || StoreRules.IsStrong("notify") || StoreRules.IsStrong("ai"));
    }

    [Fact]
    public async Task The_confirm_page_says_the_rights_in_one_sentence_and_each_strong_one_in_a_line_and_the_code_holds_exactly_those()
    {
        await using var h = await StoreHost.StartAsync();
        h.Docker.Extras["todo"] = new() { ["hubScopes"] = new[] { "agent", "vault", "bogus", "aihost" } };
        var page = (await h.GetAsync(Todo)).Html;
        Assert.Contains("Signs you in with JulOS, shows notifications, can be operated by the AI, uses the AI itself and reports its errors to JulOS.", page);
        Assert.DoesNotContain("Sign people in to this app", page);          // the ordinary rights: the sentence, no row each
        Assert.Contains("send orders to the machines in this JulOS", page);
        Assert.Contains("store its own data encrypted in JulOS", page);
        Assert.DoesNotContain("serve the other apps with AI", page);          // not the AI app: the right is not given
        Assert.DoesNotContain("bogus", page);
        Assert.True(page.IndexOf("send orders to the machines in this JulOS", StringComparison.Ordinal) < page.IndexOf("form=\"install-form\"", StringComparison.Ordinal));          // the rights stand before the button

        StoreHost.JobIdOf(await h.PostAsync(Todo, ("host", "todo.example.com"), ("reach", "home")));
        var scopes = await h.Links.ScalarAsync<string[]>("select scopes from app_install_codes where hash = $1", LinkRules.Hash(h.SentCode()));
        Assert.Equal(["agent", "ai", "notify", "report", "signin", "tools", "vault"], scopes.Order());
        Assert.Equal(1, await h.Links.CountAsync("select count(*) from account_audit where event = 'store.install' and detail like '%rights=%agent%' and detail not like '%jos_inst_%'"));
    }

    [Fact]
    public async Task The_AI_app_page_shows_aihost_as_a_strong_right_and_never_the_entry_at_itself()
    {
        await using var h = await StoreHost.StartAsync();
        h.Docker.Catalog.Add(("ai", "AI app", "1.0.0", true, "home", 0, null));
        var page = (await h.GetAsync("/store/ai/install")).Html;
        Assert.Contains("serve the other apps with AI", page);
        Assert.DoesNotContain("AI in this app", page);
    }

    // ---- Connect ----

    private static async Task<StoreHost> RunningAsync()
    {
        var h = await StoreHost.StartAsync();
        h.Docker.Installed.Add("todo");          // runs at the docker app, installed by hand: no row of the store, no link
        return h;
    }

    [Fact]
    public async Task Connect_on_an_installed_app_without_a_link_posts_connect_true_with_the_link_and_the_rights_and_keeps_a_row_of_kind_connect()
    {
        await using var h = await RunningAsync();
        h.Docker.Extras["todo"] = new() { ["hubScopes"] = new[] { "vault" } };
        var page = await h.GetAsync(TodoConnect);
        Assert.Equal(HttpStatusCode.OK, page.Status);
        Assert.Contains("todo.example.com", page.Html);          // the proposed address (Caddy's, the app has no earlier install here)
        Assert.Contains("store its own data encrypted in JulOS", page.Html);

        var job = StoreHost.JobIdOf(await h.PostAsync(TodoConnect, ("host", "todo.example.com"), ("reach", "home")));
        var start = h.Docker.Requests.Last(r => r.Method == HttpMethod.Post && r.Path.EndsWith("/installs", StringComparison.Ordinal));
        Assert.True(start.Body.GetProperty("connect").GetBoolean());
        Assert.False(start.Body.TryGetProperty("replace", out _));          // a connect never goes with replace
        Assert.Equal("todo", start.Body.GetProperty("app").GetString());
        Assert.Equal("todo.example.com", start.Body.GetProperty("host").GetString());
        Assert.Equal(OldInstall.IssuerAddress, start.Body.GetProperty("hubLink").GetProperty("hub").GetString());
        var code = h.SentCode();
        Assert.Equal(1, await h.Links.CountAsync("select count(*) from app_install_codes where hash = $1 and origin = 'https://todo.example.com' and by_store and used_at is null and 'vault' = any(scopes) and 'signin' = any(scopes)", LinkRules.Hash(code)));
        Assert.Equal("connect", await h.Links.ScalarAsync<string>("select kind from store_installs where id = $1", job));
        Assert.Equal(1, await h.Links.CountAsync("select count(*) from account_audit where event = 'store.connect' and detail not like '%jos_inst_%'"));

        // the job page: the kind and the steps of a connect in our words
        Assert.Contains("Connect: Todo", (await h.GetAsync("/store/installs/" + job)).Html);
        await h.PollAsync();
        var running = (await h.GetAsync("/store/installs/" + job)).Html;
        Assert.Contains("Connecting to JulOS", running);          // what happens for the person, not the docker app's step names
        Assert.DoesNotContain("Restart", running);

        // the app restarts with the link and links itself with the code; the poll follows the job to its end: link waiting -> linked
        h.Docker.Jobs.Values.Single().Outcome = "ok";
        await h.PollAsync();
        Assert.Contains("Waiting for the app to start and link itself", (await h.GetAsync("/store/installs/" + job)).Html);
        Assert.Equal(HttpStatusCode.OK, (await h.Links.InstallAsync(code, "https://todo.example.com")).Status);
        var done = (await h.GetAsync("/store/installs/" + job)).Html;
        Assert.Contains("Done: the app is running and has its address.", done);
        Assert.DoesNotContain("Waiting for the app to start", done);
        var tiles = (await h.GetAsync("/store")).Html;
        Assert.DoesNotContain("/store/todo/connect", tiles);          // linked
        Assert.Contains("href=\"https://todo.example.com\"", tiles);          // and it opens now
    }

    [Fact]
    public async Task Connect_proposes_the_address_the_app_has_from_its_last_install_not_a_new_one()
    {
        await using var h = await StoreHost.StartAsync();
        StoreHost.JobIdOf(await h.PostAsync(Todo, ("host", "my-todo.example.com"), ("reach", "home")));
        h.Docker.Jobs.Values.Single().Outcome = "ok";
        await h.PollAsync();
        h.Docker.Installed.Add("todo");
        h.Docker.Requests.Clear();
        var page = (await h.GetAsync(TodoConnect)).Html;          // installed by the store, its link did not arrive
        Assert.Contains("my-todo.example.com", page);
        Assert.DoesNotContain("value=\"todo.example.com\"", page);
        Assert.DoesNotContain(h.Docker.Requests, r => r.Path.Contains("/proposal/", StringComparison.Ordinal));          // no proposal asked for: the app has its address
    }

    [Fact]
    public async Task Connect_is_refused_for_caddy_the_docker_app_and_JulOS_and_before_anything_is_made()
    {
        await using var h = await StoreHost.StartAsync();
        foreach (var id in new[] { "caddy", "docker-app", "julos" })
        {
            h.Docker.Catalog.Add((id, id, "1.0.0", false, "home", 0, null));
            h.Docker.Installed.Add(id);
            Assert.Contains("are not linked in place", (await h.GetAsync($"/store/{id}/connect")).Html);          // the page has no form
            var refused = await h.PostAsync($"/store/{id}/connect", ("host", id + ".example.com"), ("reach", "home"));
            Assert.Equal(HttpStatusCode.UnprocessableEntity, refused.Status);
            Assert.Contains("not linked in place", refused.Html);
        }
        Assert.Equal(0, await h.Links.CountAsync("select count(*) from app_install_codes"));
        Assert.Equal(0, await h.Links.CountAsync("select count(*) from store_installs"));
        Assert.DoesNotContain(h.Docker.Requests, r => r.Method == HttpMethod.Post);
    }

    [Fact]
    public async Task Connect_is_refused_for_an_app_the_docker_app_does_not_run_and_for_one_that_is_linked_already()
    {
        await using var h = await StoreHost.StartAsync();
        Assert.Contains("does not run this app", (await h.GetAsync(TodoConnect)).Html);
        var notInstalled = await h.PostAsync(TodoConnect, ("host", "todo.example.com"), ("reach", "home"));
        Assert.Equal(HttpStatusCode.UnprocessableEntity, notInstalled.Status);          // the docker app is not even asked to start
        Assert.Equal(0, await h.Links.CountAsync("select count(*) from app_install_codes"));
        Assert.Equal(0, await h.Links.CountAsync("select count(*) from store_installs"));

        h.Docker.Installed.Add("todo");
        await h.Links.ConnectAsync("signin,tools");
        Assert.Contains("linked to JulOS already", (await h.GetAsync(TodoConnect)).Html);
        var again = await h.PostAsync(TodoConnect, ("host", "todo.example.com"), ("reach", "home"));
        Assert.Equal(HttpStatusCode.UnprocessableEntity, again.Status);
        Assert.Equal(0, await h.Links.CountAsync("select count(*) from app_install_codes"));
        Assert.DoesNotContain(h.Docker.Requests, r => r.Method == HttpMethod.Post);
    }

    [Fact]
    public async Task A_refusal_of_the_docker_app_for_a_connect_leaves_no_code_and_no_row()
    {
        await using var h = await RunningAsync();
        h.Docker.RefuseStart = "install_busy";
        Assert.Contains("busy with another job", (await h.PostAsync(TodoConnect, ("host", "todo.example.com"), ("reach", "home"))).Html);
        Assert.Equal(0, await h.Links.CountAsync("select count(*) from app_install_codes"));
        Assert.Equal(0, await h.Links.CountAsync("select count(*) from store_installs"));
    }

    [Fact]
    public async Task A_connect_takes_a_foreign_link_at_the_address_only_with_the_tick_like_an_install()
    {
        await using var h = await RunningAsync();
        await h.Links.ConnectAsync("signin,tools");          // linked at todo.example.com on the consent page ...
        await h.Links.Centre.Data.ExecAsync("update app_links set app_id = 'something-else' where origin = 'https://todo.example.com'", CancellationToken.None);          // ... under another id: it does not name "todo"
        var refused = await h.PostAsync(TodoConnect, ("host", "todo.example.com"), ("reach", "home"));
        Assert.Contains("Replace the existing link", refused.Html);
        Assert.Equal(0, await h.Links.CountAsync("select count(*) from app_install_codes"));
        StoreHost.JobIdOf(await h.PostAsync(TodoConnect, ("host", "todo.example.com"), ("reach", "home"), ("replace_link", "1")));
        Assert.Equal(1, await h.Links.CountAsync("select count(*) from account_audit where event = 'connect.revoke' and detail like '%by the store connect%'"));
    }

    [Fact]
    public async Task One_tap_of_Connect_replaces_a_link_made_another_way_at_the_address_the_stack_runs_at_and_nowhere_else()
    {
        await using var h = await RunningAsync();
        await h.Links.ConnectAsync("signin,tools");          // linked by hand at todo.example.com before the store knew it ...
        await h.Links.Centre.Data.ExecAsync("update app_links set app_id = 'something-else' where origin = 'https://todo.example.com'", CancellationToken.None);          // ... under an id that does not name "todo"
        h.Docker.Addresses["todo"] = "https://todo.example.com";          // the docker app says this stack runs exactly there
        StoreHost.JobIdOf((await h.TapAsync(TodoConnect)).Answer);          // one tap, no tick
        Assert.Equal(1, await h.Links.CountAsync("select count(*) from account_audit where event = 'connect.revoke' and detail like '%by the store connect%'"));
        Assert.Equal(1, await h.Links.CountAsync("select count(*) from app_install_codes where origin = 'https://todo.example.com' and by_store"));
    }

    [Fact]
    public async Task One_tap_of_Connect_on_the_tile_starts_the_job_at_once_with_the_address_the_app_has_and_a_member_gets_nothing()
    {
        await using var h = await RunningAsync();
        h.Docker.Addresses["todo"] = "https://stack-todo.example.com";          // the stack's own address (the docker app, 0.2.1-dev.12)
        var (answer, _) = await h.TapAsync(TodoConnect);
        var job = StoreHost.JobIdOf(answer);
        var start = h.Docker.Requests.Last(r => r.Method == HttpMethod.Post && r.Path.EndsWith("/installs", StringComparison.Ordinal));
        Assert.True(start.Body.GetProperty("connect").GetBoolean());
        Assert.Equal("stack-todo.example.com", start.Body.GetProperty("host").GetString());          // not the proposal: the code is bound to the address the app really has
        Assert.Equal(1, await h.Links.CountAsync("select count(*) from app_install_codes where origin = 'https://stack-todo.example.com' and by_store"));
        Assert.Equal(0, await h.Links.CountAsync("select count(*) from account_audit where event = 'stepup.confirmed'"));
        Assert.Equal("connect", await h.Links.ScalarAsync<string>("select kind from store_installs where id = $1", job));

        await using var m = await RunningAsync();
        Assert.Equal(HttpStatusCode.Forbidden, (await m.GetAsync(TodoConnect, m.Member)).Status);
        Assert.Equal(HttpStatusCode.Forbidden, (await m.Links.PostAsync(TodoConnect, m.Member, OldInstall.MemberId, ("host", "todo.example.com"), ("reach", "home"))).Status);
        Assert.Equal(HttpStatusCode.Forbidden, (await m.Links.PostAsync(TodoConnect, m.Member, OldInstall.MemberId)).Status);
        Assert.Equal(0, await m.Links.CountAsync("select count(*) from store_installs"));
        Assert.DoesNotContain(m.Docker.Requests, r => r.Method == HttpMethod.Post);
        Assert.NotEqual(HttpStatusCode.OK, (await m.Links.GetAsync(TodoConnect, null)).Status);
    }

    [Fact]
    public async Task A_tap_takes_the_known_address_in_order_stack_then_last_row_then_desk_then_the_proposal()
    {
        Assert.Equal("c.example.com", StoreRules.KnownHost("todo", "a.example.com", ["https://todo.example.com"], "https://c.example.com"));          // the stack's own address first: the docker app links the app there
        Assert.Equal("a.example.com", StoreRules.KnownHost("todo", "a.example.com", ["https://todo.example.com"], "http://c.example.com"));          // a stack address that is not https is none
        Assert.Equal("todo.example.com", StoreRules.KnownHost("todo", null, ["https://todo.example.com"], null));
        Assert.Equal("c.example.com", StoreRules.KnownHost("todo", null, ["https://notes.example.com"], "https://c.example.com"));
        Assert.Null(StoreRules.KnownHost("todo", null, ["http://todo.example.com"], null));          // the code is bound to https
        Assert.Null(StoreRules.KnownHost("todo", null, [], "c.example.com:8443"));
        Assert.Equal("c.example.com", StoreRules.AddressHost("C.Example.com"));
        Assert.Null(StoreRules.AddressHost("http://c.example.com"));
        Assert.Null(StoreRules.AddressHost("https://c.example.com/path"));
        Assert.Null(StoreRules.AddressHost("not a host"));

        await using var h = await RunningAsync();          // nothing known: the proposal of Caddy
        StoreHost.JobIdOf((await h.TapAsync(TodoConnect)).Answer);
        Assert.Equal("todo.example.com", h.Docker.Requests.Last(r => r.Method == HttpMethod.Post).Body.GetProperty("host").GetString());
    }

    [Fact]
    public void The_plain_host_of_an_app_is_its_id_under_the_domain_of_the_proposal_never_the_deduped_name()
    {
        Assert.Equal("todo.example.com", StoreRules.PlainHost("todo", "todo-2.example.com", "example.com"));
        Assert.Equal("todo.example.com", StoreRules.PlainHost("todo", "todo-2.example.com", null));          // no domain: what stands after the first label
        Assert.Equal("todo.home.example.com", StoreRules.PlainHost("todo", "todo-2.home.example.com", ""));
        Assert.Null(StoreRules.PlainHost("todo", "localhost", null));          // nothing usable: the caller keeps the proposal
    }

    [Fact]
    public async Task A_connect_without_a_known_address_sends_the_plain_name_not_the_deduped_proposal()
    {
        await using var h = await RunningAsync();
        h.Docker.ProposalHosts["todo"] = "todo-2.example.com";          // the plain name is used by something else at the docker app: it repoints a dead route or refuses with host_taken
        Assert.Contains("todo.example.com", (await h.GetAsync(TodoConnect)).Html);          // the page shows the name the tap will send
        StoreHost.JobIdOf((await h.TapAsync(TodoConnect)).Answer);
        Assert.Equal("todo.example.com", h.Docker.Requests.Last(r => r.Method == HttpMethod.Post).Body.GetProperty("host").GetString());
        Assert.Equal(1, await h.Links.CountAsync("select count(*) from app_install_codes where origin = 'https://todo.example.com' and by_store"));
        Assert.Equal(0, await h.Links.CountAsync("select count(*) from app_install_codes where origin = 'https://todo-2.example.com'"));
    }

    [Fact]
    public async Task The_address_of_a_job_that_did_not_succeed_is_never_reused_the_connect_sends_the_plain_name()
    {
        await using var h = await RunningAsync();
        h.Docker.ProposalHosts["todo"] = "todo-2.example.com";
        // tonight's fault: a failed connect at todo-2 left its host in the store's rows; the next tap must not take it up again
        await h.Links.Centre.Data.ExecAsync("insert into store_installs (id, kind, app, label, host, origin, state, outcome, started_at) values ($1, 'connect', 'todo', 'To-Do', 'todo-2.example.com', 'https://todo-2.example.com', 'failed', 'failed', now())", CancellationToken.None, Guid.NewGuid());
        StoreHost.JobIdOf((await h.TapAsync(TodoConnect)).Answer);
        Assert.Equal("todo.example.com", h.Docker.Requests.Last(r => r.Method == HttpMethod.Post).Body.GetProperty("host").GetString());
    }

    [Fact]
    public async Task A_known_address_is_sent_as_it_is_even_when_the_proposal_is_another()
    {
        await using var h = await RunningAsync();
        h.Docker.ProposalHosts["todo"] = "todo-2.example.com";
        h.Docker.Addresses["todo"] = "https://stack-todo.example.com";
        StoreHost.JobIdOf((await h.TapAsync(TodoConnect)).Answer);
        Assert.Equal("stack-todo.example.com", h.Docker.Requests.Last(r => r.Method == HttpMethod.Post).Body.GetProperty("host").GetString());          // the docker app answers invalid for a different host of a stack that has one
        Assert.DoesNotContain(h.Docker.Requests, r => r.Path.Contains("/proposal/", StringComparison.Ordinal));
    }

    [Fact]
    public async Task The_codes_host_taken_and_link_no_place_have_words_in_both_languages_as_a_refusal_and_as_the_end_of_a_job()
    {
        Assert.Equal("host_taken", StoreRules.Code("host_taken"));
        Assert.Equal("link_no_place", StoreRules.Code("link_no_place"));
        await using var h = await RunningAsync();
        h.Docker.RefuseStart = "host_taken";
        Assert.Contains("used by something else", (await h.PostAsync(TodoConnect, ("host", "todo.example.com"), ("reach", "home"))).Html);
        h.Docker.RefuseStart = "link_no_place";
        Assert.Contains("data folder was not found", (await h.PostAsync(TodoConnect, ("host", "todo.example.com"), ("reach", "home"))).Html);
        h.Docker.RefuseStart = null;

        // a job that ends failed with the code: the page of the job says it, with the address
        var job = StoreHost.JobIdOf(await h.PostAsync(TodoConnect, ("host", "todo.example.com"), ("reach", "home")));
        h.Docker.Jobs.Values.Single().Outcome = "host_taken";
        await h.PollAsync();
        var failed = (await h.GetAsync("/store/installs/" + job)).Html;
        Assert.Contains("The address todo.example.com is used by something else", failed);

        // both languages have both words (the same keys, I18N-01)
        var texts = Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", "..", "src", "JulOS", "Texts");
        foreach (var lang in new[] { "de", "en" })
        {
            var file = File.ReadAllLines(Path.Combine(texts, lang + ".txt"));
            foreach (var key in new[] { "err.store.host_taken", "err.store.link_no_place", "store.failed.host_taken", "store.failed.link_no_place" })
                Assert.Contains(file, l => l.StartsWith(key + " = ", StringComparison.Ordinal) && l.Length > key.Length + 8);
        }
    }

    // ---- Connect asks the running app (the connect block of its about, base decision 772) ----

    private static JsonElement Block(string json) => JsonDocument.Parse(json).RootElement;

    [Fact]
    public void The_connect_block_of_an_about_is_read_all_or_nothing_and_a_wrong_one_is_none()
    {
        var ok = JulOS.Desktop.AboutClient.ParseConnect(Block("""{"back":"/connect/back","roles":["admin","member"],"scopes":["ai","signin","notify"]}"""))!;
        Assert.Equal("/connect/back", ok.Back);
        Assert.Equal(["admin", "member"], ok.Roles);
        Assert.Equal(["ai", "signin", "notify"], ok.Scopes);
        Assert.NotNull(JulOS.Desktop.AboutClient.ParseConnect(Block("""{"back":"/connect/back","roles":["admin"],"scopes":[]}""")));
        foreach (var bad in new[]
        {
            """{"back":"https://evil.example.com/x","roles":["admin"],"scopes":[]}""",          // not a path of the app itself
            """{"back":"//evil.example.com/x","roles":["admin"],"scopes":[]}""",
            """{"back":"/a/../b","roles":["admin"],"scopes":[]}""",
            """{"back":"/a\\b","roles":["admin"],"scopes":[]}""",
            """{"back":"connect/back","roles":["admin"],"scopes":[]}""",
            """{"roles":["admin"],"scopes":[]}""",
            """{"back":"/b","roles":[],"scopes":[]}""",                                          // no role
            """{"back":"/b","roles":["Admin"],"scopes":[]}""",                                   // not a role key
            """{"back":"/b","roles":["admin","admin"],"scopes":[]}""",
            """{"back":"/b","roles":["admin"],"scopes":["not ok"]}""",
            """{"back":"/b","roles":["admin"],"scopes":[5]}""",
            """{"back":"/b","roles":"admin","scopes":[]}""",
            """["admin"]""",
        }) Assert.Null(JulOS.Desktop.AboutClient.ParseConnect(Block(bad)));
    }

    private const string TodoAbout = """{"contract":1,"id":"todo","connect":{"back":"/connect/back","roles":["admin","member","viewer"],"scopes":["ai","signin","notify","vault","hosts","bogus words"]}}""";

    private static async Task<(string Roles, string Redirect, string[] Scopes)> CodeOfAsync(StoreHost h) =>
        await h.Links.Centre.Data.QueryAsync("select signin_roles, signin_redirect, scopes from app_install_codes where hash = $1", r => (r.GetString(0), r.GetString(1), r.GetFieldValue<string[]>(2)), CancellationToken.None, LinkRules.Hash(h.SentCode())) is [var one] ? one : throw new Xunit.Sdk.XunitException("no code");

    [Fact]
    public async Task Connect_takes_the_roles_and_plain_rights_from_the_about_of_the_running_app_and_keeps_the_strong_ones_to_what_the_tile_showed()
    {
        await using var h = await RunningAsync();
        h.Docker.Addresses["todo"] = "https://todo.example.com";
        h.Docker.Extras["todo"] = new() { ["hubScopes"] = new[] { "vault" } };          // the tile shows "vault"
        h.Apps.Abouts["todo.example.com"] = (HttpStatusCode.OK, TodoAbout.Replace(",\"bogus words\"", ""));
        Assert.Contains("store its own data encrypted in JulOS", (await h.GetAsync(TodoConnect)).Html);
        StoreHost.JobIdOf(await h.PostAsync(TodoConnect, ("quick", "1")));
        Assert.Contains("https://todo.example.com/api/about", h.Apps.Asked);          // the read is at the origin the connect will use
        var (roles, redirect, scopes) = await CodeOfAsync(h);
        Assert.Equal("admin,member,viewer", roles);
        Assert.Equal("https://todo.example.com/api/auth/hub/callback", redirect);          // the sign-in callback every base app has, never the way back of the connect page
        Assert.Equal(["ai", "notify", "report", "signin", "tools", "vault"], scopes.Order());          // "hosts" is only in the app's own about: a strong right the owner did not see is not given
        Assert.DoesNotContain("hosts", scopes);
    }

    [Fact]
    public async Task Connect_falls_back_to_the_catalog_when_the_app_does_not_answer_or_its_block_is_bad()
    {
        foreach (var answer in new (HttpStatusCode, string)?[] { null, (HttpStatusCode.InternalServerError, "{}"), (HttpStatusCode.OK, "not json"), (HttpStatusCode.OK, """{"id":"todo"}"""), (HttpStatusCode.OK, """{"connect":{"back":"//evil.example.com","roles":["x"],"scopes":["vault"]}}""") })
        {
            await using var h = await RunningAsync();
            h.Docker.Addresses["todo"] = "https://todo.example.com";
            if (answer is { } a) h.Apps.Abouts["todo.example.com"] = a;
            StoreHost.JobIdOf((await h.TapAsync(TodoConnect)).Answer);
            var (roles, redirect, scopes) = await CodeOfAsync(h);
            Assert.Equal("admin,member", roles);
            Assert.Equal("https://todo.example.com/api/auth/hub/callback", redirect);
            Assert.Equal(["ai", "notify", "report", "signin", "tools"], scopes.Order());          // nothing the bad block said got in
        }
    }

    // ---- the minimum base of a running app (decision 125) ----

    [Theory]
    [InlineData("""{"id":"todo","baseVersion":"2.0.1-dev.38"}""")]
    [InlineData("""{"id":"todo","baseVersion":"2.0.1"}""")]
    [InlineData("""{"id":"todo"}""")]                                     // no version field: not judged
    [InlineData("not json")]                                              // an about nobody can read: not blocked
    public async Task Connect_passes_an_app_at_or_above_the_minimum_base_or_one_that_does_not_say(string about)
    {
        await using var h = await RunningAsync();
        h.Docker.Addresses["todo"] = "https://todo.example.com";
        h.Apps.Abouts["todo.example.com"] = (HttpStatusCode.OK, about);
        StoreHost.JobIdOf((await h.TapAsync(TodoConnect)).Answer);
        Assert.Equal(1, await h.Links.CountAsync("select count(*) from app_install_codes"));
    }

    [Theory]
    [InlineData("2.0.1-dev.30")]
    [InlineData("2.0.1-dev.9")]
    [InlineData("1.4.0")]
    [InlineData("nonsense")]                                              // a version field nobody can read counts as too old
    public async Task Connect_refuses_an_app_whose_base_is_too_old_with_the_sentence_before_any_code_is_made(string version)
    {
        await using var h = await RunningAsync();
        h.Docker.Addresses["todo"] = "https://todo.example.com";
        h.Apps.Abouts["todo.example.com"] = (HttpStatusCode.OK, $$"""{"id":"todo","baseVersion":"{{version}}"}""");
        var (answer, page) = await h.TapAsync(TodoConnect);
        Assert.Equal(HttpStatusCode.UnprocessableEntity, answer.Status);          // a refusal of the store's own
        Assert.Contains("This app is too old for JulOS. Update it first (it needs base 2.0.1-dev.38 or newer).", answer.Html);
        Assert.Equal(0, await h.Links.CountAsync("select count(*) from app_install_codes"));
        Assert.Equal(0, await h.Links.CountAsync("select count(*) from store_installs"));
        Assert.DoesNotContain(h.Docker.Requests, r => r.Method == HttpMethod.Post);          // the docker app is not asked to start
    }

    [Fact]
    public async Task Connect_and_install_do_not_block_when_the_about_cannot_be_read()
    {
        await using var h = await RunningAsync();
        h.Docker.Addresses["todo"] = "https://todo.example.com";          // no stand-in answer: the app does not answer its about
        StoreHost.JobIdOf((await h.TapAsync(TodoConnect)).Answer);
        await using var fresh = await StoreHost.StartAsync();          // a fresh install: not running, its about is never read
        StoreHost.JobIdOf((await fresh.TapAsync(Todo)).Answer);
        Assert.DoesNotContain("https://todo.example.com/api/about", fresh.Apps.Asked);
    }

    [Fact]
    public void The_declared_rights_of_the_catalog_and_the_about_are_joined_with_strong_ones_only_from_the_catalog()
    {
        Assert.Equal(["vault", "ai"], StoreRules.DeclaredFor(["vault"], ["vault", "ai", "agent", "hosts", "aihost"]));
        Assert.Equal(["agent", "ai"], StoreRules.DeclaredFor(["agent"], ["ai"]));
        Assert.Equal(["ai"], StoreRules.DeclaredFor(null, ["ai", "vault"]));
        Assert.Empty(StoreRules.DeclaredFor(null, null));
    }

    // ---- re-link at the right address (the app moved from ai-2 to ai) ----

    [Fact]
    public async Task An_app_linked_at_another_address_than_its_stack_shows_Connect_and_the_new_link_ends_the_old_one_and_moves_the_AI_origin()
    {
        await using var h = await StoreHost.StartAsync();
        h.Docker.Catalog.Add(("ai", "AI app", "1.0.0", true, "home", 0, null));
        h.Docker.Installed.Add("ai");
        h.Docker.SystemApps.Add("ai");
        const string Old = "https://ai-2.example.com", New = "https://ai.example.com";
        StoreHost.JobIdOf(await h.PostAsync("/store/ai/install", ("host", "ai-2.example.com"), ("reach", "home")));
        Assert.Equal(HttpStatusCode.OK, (await h.Links.InstallAsync(h.SentCode(), Old)).Status);          // linked at ai-2: the AI app, its origin
        h.Docker.Jobs.Values.Last().Outcome = "ok";
        await h.PollAsync();
        Assert.Equal(Old, await h.Links.ScalarAsync<string>("select value #>> '{}' from instance_settings where key = 'tools.ai_origin'"));
        Assert.Equal(0, HrefCount((await h.GetAsync("/store")).Html, "/store/ai/connect"));          // stack unknown: linked is linked

        h.Docker.Addresses["ai"] = New;          // the docker app moved the route: its address is ai now
        Assert.Equal(2, HrefCount((await h.GetAsync("/store")).Html, "/store/ai/connect"));          // the link at ai-2 does not count any more: Connect stands as a key and as a line of the "⋯" (the width shows one)
        StoreHost.JobIdOf(await h.PostAsync("/store/ai/connect", ("quick", "1")));          // the tap on the page, where the strong right is said
        Assert.Equal("ai.example.com", h.Docker.Requests.Last(r => r.Method == HttpMethod.Post).Body.GetProperty("host").GetString());
        Assert.Equal(HttpStatusCode.OK, (await h.Links.InstallAsync(h.SentCode(), New)).Status);

        Assert.Equal(1, await h.Links.CountAsync("select count(*) from app_links l join connected_apps a on a.id = l.connected_app_id where l.app_id = 'ai' and a.key_hash is not null and a.revoked_at is null"));
        Assert.Equal(1, await h.Links.CountAsync("select count(*) from connected_apps where origin = $1 and key_hash is not null and revoked_at is null", New));
        Assert.Equal(0, await h.Links.CountAsync("select count(*) from connected_apps where origin = $1 and key_hash is not null and revoked_at is null", Old));
        Assert.Equal(New, await h.Links.ScalarAsync<string>("select value #>> '{}' from instance_settings where key = 'tools.ai_origin'"));
        // the old origin's sign-in client is blocked
        Assert.Equal(0, await h.Links.CountAsync("select count(*) from oidc_apps o join app_links l on l.oidc_app_id = o.id where l.origin = $1 and o.enabled", Old));
        Assert.Equal(1, await h.Links.CountAsync("select count(*) from account_audit where event = 'connect.revoke' and detail like '%replaced by the store%' and detail not like '%jos_inst_%'"));
        Assert.Equal(0, HrefCount((await h.GetAsync("/store")).Html, "/store/ai/connect"));          // linked at the place it runs: no Connect
    }

    [Fact]
    public async Task A_link_at_the_stack_address_is_linked_and_a_connect_for_it_is_refused()
    {
        await using var h = await RunningAsync();
        await h.Links.ConnectAsync("signin,tools");          // https://todo.example.com
        h.Docker.Addresses["todo"] = "https://todo.example.com";
        Assert.Equal(0, FormCount((await h.GetAsync("/store")).Html, "/store/todo/connect"));
        var again = await h.PostAsync(TodoConnect, ("host", "todo.example.com"), ("reach", "home"));
        Assert.Equal(HttpStatusCode.UnprocessableEntity, again.Status);
        h.Docker.Addresses["todo"] = "https://other-todo.example.com";          // the stack is elsewhere: the old link is at the wrong place, Connect is allowed
        Assert.Equal(1, FormCount((await h.GetAsync("/store")).Html, "/store/todo/connect"));
        StoreHost.JobIdOf((await h.TapAsync(TodoConnect)).Answer);
    }

    [Fact]
    public async Task A_member_cannot_connect_the_app_again()
    {
        await using var h = await RunningAsync();
        Assert.Equal(HttpStatusCode.Forbidden, (await h.Links.PostAsync(TodoConnect, h.Member, OldInstall.MemberId, ("host", "todo.example.com"), ("reach", "home"))).Status);
    }

    [Fact]
    public async Task A_tap_without_an_address_and_without_Caddy_leads_to_the_page_of_the_app_with_the_reason_and_makes_nothing()
    {
        await using var h = await StoreHost.StartAsync();
        h.Docker.CaddyConnected = false;
        var (answer, _) = await h.TapAsync(Todo);
        Assert.Equal(HttpStatusCode.UnprocessableEntity, answer.Status);
        Assert.Contains("Caddy is not connected", answer.Html);
        Assert.Contains("name=\"host\"", answer.Html);          // the form to type the address
        Assert.Equal(0, await h.Links.CountAsync("select count(*) from app_install_codes"));
        Assert.Equal(0, await h.Links.CountAsync("select count(*) from store_installs"));
    }

    [Fact]
    public async Task An_app_with_strong_rights_is_installed_from_its_page_that_says_them_and_the_job_page_says_what_its_code_gave()
    {
        await using var h = await StoreHost.StartAsync();
        h.Docker.Extras["todo"] = new() { ["hubScopes"] = new[] { "agent", "vault" } };
        var tiles = (await h.GetAsync("/store")).Html;
        Assert.Equal(0, FormCount(tiles, "/store/todo/install"));          // strong rights: no tap from the list, the key leads to the page that says them
        Assert.Equal(2, HrefCount(tiles, Todo));          // the name and the key, which leads to the page: no "Details" that repeats it
        var app = (await h.GetAsync(Todo)).Html;
        Assert.Contains("send orders to the machines in this JulOS", app);
        Assert.Contains("store its own data encrypted in JulOS", app);
        var job = StoreHost.JobIdOf(await h.PostAsync(Todo, ("quick", "1")));
        var page = (await h.GetAsync("/store/installs/" + job)).Html;
        Assert.Contains("Rights given", page);
        Assert.Contains("store its own data encrypted in JulOS", page);
        Assert.Contains("send orders to the machines in this JulOS", page);
        Assert.Equal(["agent", "ai", "notify", "report", "signin", "tools", "vault"], (await h.Links.ScalarAsync<string[]>("select rights from store_installs where id = $1", job)).Order());
    }

    [Fact]
    public async Task A_skipped_step_counts_as_done_and_has_its_word()
    {
        await using var h = await RunningAsync();
        var job = StoreHost.JobIdOf((await h.TapAsync(TodoConnect)).Answer);
        var fake = h.Docker.Jobs.Values.Single();
        (fake.Outcome, fake.AddressSkipped) = ("ok", true);
        await h.PollAsync();
        var page = (await h.GetAsync("/store/installs/" + job)).Html;
        Assert.Contains("b-steptimeline", page);          // a skipped step shows as done
        Assert.Equal("skipped", await h.Links.ScalarAsync<string>("select steps -> 2 ->> 'state' from store_installs where id = $1", job));
        var progress = JulOS.Store.InstallJob.Progress(new InstallRow(job, "connect", "todo", "Todo", null, null, null, false, "done", "ok", null, null, null, null, [new("link", "done", null), new("restart", "done", null), new("address", "skipped", null)], [], DateTimeOffset.UnixEpoch, null));
        Assert.Equal(3L, progress.Done);
    }

    // ---- the tiles ----

    private static int FormCount(string html, string action) => System.Text.RegularExpressions.Regex.Matches(html, "action=\"" + System.Text.RegularExpressions.Regex.Escape(action) + "\"").Count;

    private static int HrefCount(string html, string href) => System.Text.RegularExpressions.Regex.Matches(html, "href=\"" + System.Text.RegularExpressions.Regex.Escape(href) + "\"").Count;

    [Fact]
    public async Task An_installed_app_without_a_link_shows_Connect_a_linked_one_does_not_and_the_docker_app_and_Caddy_never_do()
    {
        await using var h = await RunningAsync();
        h.Docker.Catalog.Add(("caddy", "Caddy", "1.0.0", false, "home", 0, null));
        h.Docker.Catalog.Add(("docker-app", "Docker app", "1.0.0", false, "home", 0, null));
        h.Docker.Catalog.Add(("ai", "AI app", "1.0.0", false, "home", 0, null));
        h.Docker.Installed.UnionWith(["caddy", "docker-app", "ai"]);
        h.Docker.SystemApps.UnionWith(["caddy", "docker-app", "ai"]);
        var html = (await h.GetAsync("/store")).Html;
        Assert.Equal(1, FormCount(html, "/store/todo/connect"));
        Assert.Equal(1, HrefCount(html, "/store/ai/connect"));          // a system app that runs and has no link: Connect too (a strong right: by way of its page)
        Assert.Equal(0, FormCount(html, "/store/caddy/connect") + HrefCount(html, "/store/caddy/connect"));
        Assert.Equal(0, FormCount(html, "/store/docker-app/connect") + HrefCount(html, "/store/docker-app/connect"));
        Assert.Equal(1, HrefCount(html, "/store/todo/install"));          // the name only: no Install for an app that runs
        Assert.Equal(0, FormCount(html, "/store/todo/install"));

        await h.Links.ConnectAsync("signin,tools");
        Assert.Equal(0, FormCount((await h.GetAsync("/store")).Html, "/store/todo/connect"));          // linked: Open, no Connect
    }

    [Fact]
    public async Task A_system_app_that_is_not_installed_shows_Install()
    {
        await using var h = await StoreHost.StartAsync();
        h.Docker.SystemApps.Add("notes");
        var html = (await h.GetAsync("/store")).Html;
        Assert.Equal(3, HrefCount(html, "/store/notes/install"));          // the name, "Details" as a key and as a line of the "⋯" ...
        Assert.Equal(1, FormCount(html, "/store/notes/install"));          // ... and the Install tap
    }

    [Fact]
    public async Task A_leftover_shows_the_note_Found_not_running_and_Install()
    {
        await using var h = await StoreHost.StartAsync();
        h.Docker.Extras["notes"] = new() { ["leftover"] = true };
        var html = (await h.GetAsync("/store")).Html;
        Assert.Contains("Found, not running", html);
        Assert.Equal(3, HrefCount(html, "/store/notes/install"));          // the name, "Details" as a key and as a line of the "⋯"
        Assert.Equal(1, FormCount(html, "/store/notes/install"));
        Assert.Contains("what is left of this app", (await h.GetAsync("/store/notes/install")).Html);
        h.Docker.Extras["notes"] = new() { ["leftover"] = false };
        Assert.DoesNotContain("Found, not running", (await h.GetAsync("/store")).Html);
    }

    // ---- Open for an app the store did not install ----

    [Fact]
    public async Task Open_falls_back_to_the_origin_of_the_live_link_for_an_app_the_store_did_not_install()
    {
        await using var h = await RunningAsync();
        Assert.DoesNotContain("href=\"https://todo.example.com\"", (await h.GetAsync("/store")).Html);          // no link, no row: Connect, no address to open
        await h.Links.ConnectAsync("signin,tools");
        var html = (await h.GetAsync("/store")).Html;
        Assert.Equal(3, HrefCount(html, "https://todo.example.com"));          // the key "Open", and "Open in new tab" as a key and as a line of the "⋯"
        Assert.Contains("noopener", html);
    }

    [Fact]
    public void The_desk_origin_fits_an_app_only_when_exactly_one_matches_and_never_a_foreign_scheme()
    {
        Assert.Equal("https://todo.example.com", StoreRules.OriginFor("todo", ["https://notes.example.com", "https://todo.example.com"]));
        Assert.Null(StoreRules.OriginFor("todo", ["https://todo.example.com", "https://todo.example.net"]));          // two fit: none is guessed
        Assert.Null(StoreRules.OriginFor("todo", ["https://notes.example.com"]));
        Assert.Null(StoreRules.OriginFor("todo", ["ftp://todo.example.com", "javascript://todo.example.com"]));
        Assert.Null(StoreRules.OriginFor("todo", []));
    }
}

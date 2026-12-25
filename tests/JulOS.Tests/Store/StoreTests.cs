using System.Net;
using Base.Data;
using JulOS.Store;
using JulOS.Tests.Import;
using JulOS.Tests.Links;

namespace JulOS.Tests.Store;

/// <summary>
/// The store (docs/ON-BASE.md step 4, S4): against a stand-in for the docker app that follows its contract. JulOS proposes the address, the owner confirms ONCE (editing the address if he likes), the install code is made for that very origin, the docker app is sent the link to the hub,
/// the job is polled to its end and the app links itself with the code; questions, Caddy missing, a refusal, an uninstall and a reinstall go the way the contract says, and nobody but the owner gets in. Every origin, key and code here is made up (SEC-06).
/// </summary>
public class StoreTests
{
    private const string Todo = "/store/todo/install";

    [Fact]
    public async Task The_proposal_is_shown_the_owner_edits_the_address_confirms_once_and_the_code_is_made_for_that_origin()
    {
        await using var h = await StoreHost.StartAsync();
        var page = await h.GetAsync(Todo);
        Assert.Equal(HttpStatusCode.OK, page.Status);
        Assert.Contains("todo.example.com", page.Html);          // Caddy's proposal is in the field
        Assert.Contains("At home only", page.Html);

        var answer = await h.PostAsync(Todo, ("host", "My-Todo.Example.com"), ("reach", "home"));
        var job = StoreHost.JobIdOf(answer);

        // what the docker app was sent: the address as edited (lower case), the reach, and the link to the hub with a code made for exactly that origin
        var start = h.Docker.Requests.Last(r => r.Path.EndsWith("/installs", StringComparison.Ordinal) && r.Method == HttpMethod.Post);
        Assert.Equal("my-todo.example.com", start.Body.GetProperty("host").GetString());
        Assert.Equal("home", start.Body.GetProperty("reach").GetString());
        Assert.Equal(OldInstall.IssuerAddress, start.Body.GetProperty("hubLink").GetProperty("hub").GetString());
        Assert.False(start.Body.GetProperty("hubLink").TryGetProperty("hubInner", out _));
        Assert.Equal(FakeDockerApp.Key, start.Bearer);
        var code = h.SentCode();
        Assert.StartsWith("jos_inst_", code);
        Assert.Equal(1, await h.Links.CountAsync("select count(*) from app_install_codes where hash = $1 and origin = 'https://my-todo.example.com' and by_store and issued_by is null and used_at is null", JulOS.Links.LinkRules.Hash(code)));
        Assert.Equal(1, await h.Links.CountAsync("select count(*) from store_installs where id = $1 and kind = 'install' and state = 'running' and host = 'my-todo.example.com'", job));
        Assert.DoesNotContain(code, (await h.GetAsync("/store/installs/" + job)).Html);          // the code is nowhere a page can show it

        // the job runs, then ends; the worker follows it
        Assert.Equal(1, await h.PollAsync());
        Assert.Contains("Working", (await h.GetAsync("/store/installs/" + job)).Html);
        h.Docker.Jobs.Values.Single().Outcome = "ok";
        h.Docker.Jobs.Values.Single().Address = "https://my-todo.example.com";
        Assert.Equal(1, await h.PollAsync());
        Assert.Equal(0, await h.PollAsync());          // nothing runs any more
        var done = await h.GetAsync("/store/installs/" + job);
        Assert.Contains("Done: the app is running and has its address.", done.Html);
        Assert.Contains("https://my-todo.example.com", done.Html);

        // the app starts and links itself with the code: the link is the store's
        var (status, _) = await h.Links.InstallAsync(code, "https://my-todo.example.com");
        Assert.Equal(HttpStatusCode.OK, status);
        Assert.Equal(1, await h.Links.CountAsync("select count(*) from app_links where origin = 'https://my-todo.example.com' and by_store and installed_by is null"));
        var scopes = await h.Links.ScalarAsync<string[]>("select scopes from connected_apps where origin = 'https://my-todo.example.com'");
        Assert.Contains("signin", scopes);
        Assert.Contains("tools", scopes);
        Assert.Contains("ai", scopes);          // the AI app is connected (the stand-in)
        h.Docker.Installed.Add("todo");
        Assert.DoesNotContain("/store/todo/connect", (await h.GetAsync("/store")).Html);          // linked: no Connect
        Assert.Contains("Installed by JulOS", (await h.Links.GetAsync("/centre/apps/" + await h.Links.ScalarAsync<Guid>("select oidc_app_id from app_links"), h.Owner)).Html);
    }

    [Fact]
    public async Task Without_Caddy_no_address_is_proposed_and_the_owner_types_one()
    {
        await using var h = await StoreHost.StartAsync();
        h.Docker.CaddyConnected = false;
        var page = await h.GetAsync(Todo);
        Assert.Equal(HttpStatusCode.OK, page.Status);
        Assert.Contains("Caddy is not connected to the docker app: no address is proposed", page.Html);
        Assert.DoesNotContain("todo.example.com", page.Html);
        Assert.Contains("Caddy is not connected to the docker app, so it cannot propose", (await h.GetAsync("/store")).Html);

        // an install with no address at all is refused before anything is made
        var empty = await h.PostAsync(Todo, ("host", ""), ("reach", "home"));
        Assert.Equal(HttpStatusCode.UnprocessableEntity, empty.Status);
        Assert.Contains("full host name", empty.Html);
        Assert.Equal(0, await h.Links.CountAsync("select count(*) from app_install_codes"));

        StoreHost.JobIdOf(await h.PostAsync(Todo, ("host", "typed.example.com"), ("reach", "home")));
        Assert.Equal(1, await h.Links.CountAsync("select count(*) from app_install_codes where origin = 'https://typed.example.com'"));
    }

    [Fact]
    public async Task A_question_of_the_docker_app_is_shown_with_the_link_to_answer_it_there()
    {
        await using var h = await StoreHost.StartAsync();
        var job = StoreHost.JobIdOf(await h.PostAsync("/store/notes/install", ("host", "notes.example.com"), ("reach", "internet")));
        h.Docker.Jobs.Values.Single().Question = "exceptions";
        await h.PollAsync();
        var page = await h.GetAsync("/store/installs/" + job);
        Assert.Contains("asks you to confirm the exceptions", page.Html);
        Assert.Contains($"href=\"{StoreHost.DockerOrigin}/installs/{h.Docker.Jobs.Values.Single().Id}/answer\"", page.Html);
        // the answer is the docker app's: JulOS has no call that says yes
        Assert.DoesNotContain(h.Docker.Requests, r => r.Path.Contains("answer", StringComparison.Ordinal));
        // the install page names the exceptions before the click
        Assert.Contains("2 exception(s)", (await h.GetAsync("/store/notes/install")).Html);
    }

    [Fact]
    public async Task A_job_that_the_docker_app_does_not_know_any_more_ends_as_lost_and_one_that_never_ends_times_out()
    {
        await using var h = await StoreHost.StartAsync();
        var gone = StoreHost.JobIdOf(await h.PostAsync(Todo, ("host", "todo.example.com"), ("reach", "home")));
        h.Docker.Jobs.Clear();
        await h.PollAsync();
        Assert.Contains("does not know this job any more", (await h.GetAsync("/store/installs/" + gone)).Html);

        var slow = StoreHost.JobIdOf(await h.PostAsync("/store/notes/install", ("host", "notes.example.com"), ("reach", "home")));
        h.Docker.Reachable = false;
        await h.PollAsync();
        Assert.Equal("running", await h.Links.ScalarAsync<string>("select state from store_installs where id = $1", slow));          // not reachable now: it stays as it is
        h.Links.Centre.Clock.Advance(TimeSpan.FromHours(4));
        await h.PollAsync();
        Assert.Equal("timeout", await h.Links.ScalarAsync<string>("select outcome from store_installs where id = $1", slow));
    }

    [Fact]
    public async Task A_job_that_the_docker_app_keeps_answering_without_an_outcome_times_out_and_frees_the_app()
    {
        await using var h = await StoreHost.StartAsync();
        var slow = StoreHost.JobIdOf(await h.PostAsync(Todo, ("host", "todo.example.com"), ("reach", "home")));
        h.Links.Centre.Clock.Advance(TimeSpan.FromHours(2));
        await h.PollAsync();
        Assert.Equal("running", await h.Links.ScalarAsync<string>("select state from store_installs where id = $1", slow));          // inside the limit it goes on
        h.Links.Centre.Clock.Advance(TimeSpan.FromHours(2));
        await h.PollAsync();
        Assert.Equal("failed", await h.Links.ScalarAsync<string>("select state from store_installs where id = $1", slow));
        Assert.Equal("timeout", await h.Links.ScalarAsync<string>("select outcome from store_installs where id = $1", slow));
        Assert.DoesNotContain("still running", (await h.PostAsync(Todo, ("host", "todo.example.com"), ("reach", "home"))).Html);          // the app is no longer busy
    }

    [Fact]
    public async Task A_refusal_of_the_docker_app_leaves_no_code_and_no_row_and_is_said_in_words()
    {
        await using var h = await StoreHost.StartAsync();
        h.Docker.RefuseStart = "db_not_configured";
        var refused = await h.PostAsync("/store/notes/install", ("host", "notes.example.com"), ("reach", "home"));
        Assert.Equal(HttpStatusCode.UnprocessableEntity, refused.Status);
        Assert.Contains("no shared database server", refused.Html);
        Assert.Equal(0, await h.Links.CountAsync("select count(*) from app_install_codes"));
        Assert.Equal(0, await h.Links.CountAsync("select count(*) from store_installs"));

        h.Docker.RefuseStart = "something_the_contract_does_not_name";
        Assert.Contains("could not do it", (await h.PostAsync(Todo, ("host", "todo.example.com"), ("reach", "home"))).Html);
        h.Docker.RefuseStart = null;
        h.Docker.Reachable = false;
        Assert.Contains("does not answer", (await h.PostAsync(Todo, ("host", "todo.example.com"), ("reach", "home"))).Html);
        Assert.Equal(0, await h.Links.CountAsync("select count(*) from app_install_codes"));
    }

    [Fact]
    public async Task A_blocked_app_and_the_address_of_JulOS_itself_can_not_be_installed()
    {
        await using var h = await StoreHost.StartAsync();
        Assert.Contains("does not install this app now", (await h.GetAsync("/store/old/install")).Html);          // store.blocked_text: the docker app's own reason is not printed (SD-05)
        Assert.Contains("This address belongs to JulOS", (await h.PostAsync(Todo, ("host", "julos.example.com"), ("reach", "home"))).Html);
        Assert.Contains("This address belongs to JulOS", (await h.PostAsync(Todo, ("host", "docker.example.com"), ("reach", "home"))).Html);
        Assert.Equal(0, await h.Links.CountAsync("select count(*) from app_install_codes"));
        // protection is for the internet only
        Assert.Equal(HttpStatusCode.UnprocessableEntity, (await h.PostAsync(Todo, ("host", "todo.example.com"), ("reach", "home"), ("protected", "1"))).Status);
        Assert.Equal(0, await h.Links.CountAsync("select count(*) from app_install_codes"));
    }

    [Fact]
    public async Task A_second_install_of_the_same_app_waits_for_the_first()
    {
        await using var h = await StoreHost.StartAsync();
        StoreHost.JobIdOf(await h.PostAsync(Todo, ("host", "todo.example.com"), ("reach", "home")));
        Assert.Contains("still running", (await h.PostAsync(Todo, ("host", "todo.example.com"), ("reach", "home"))).Html);
        Assert.Equal(1, await h.Links.CountAsync("select count(*) from app_install_codes"));
    }

    [Fact]
    public async Task A_link_made_by_the_owner_is_not_taken_over_but_one_the_store_made_is_replaced_by_a_new_install()
    {
        await using var h = await StoreHost.StartAsync();
        await h.Links.ConnectAsync("signin,tools");          // on the consent page, for https://todo.example.com
        var refused = await h.PostAsync(Todo, ("host", "todo.example.com"), ("reach", "home"));
        Assert.Contains("Replace the existing link", refused.Html);          // the box appears with the field problem
        Assert.Equal(0, await h.Links.CountAsync("select count(*) from app_install_codes"));
        Assert.Equal(1, await h.Links.CountAsync("select count(*) from connected_apps where origin = 'https://todo.example.com' and key_hash is not null and revoked_at is null"));          // the link is untouched

        // an app the store installed: a second install for the same address replaces its link (the code says so)
        h.Docker.Catalog.Add(("calendar", "Calendar", "1.0.0", false, "home", 0, null));
        StoreHost.JobIdOf(await h.PostAsync("/store/calendar/install", ("host", "cal.example.com"), ("reach", "home")));
        var first = h.SentCode();
        Assert.Equal(HttpStatusCode.OK, (await h.Links.InstallAsync(first, "https://cal.example.com")).Status);
        h.Docker.Jobs.Values.Last().Outcome = "ok";
        await h.PollAsync();
        StoreHost.JobIdOf(await h.PostAsync("/store/calendar/install", ("host", "cal.example.com"), ("reach", "home")));
        var second = h.SentCode();
        Assert.Equal(1, await h.Links.CountAsync("select count(*) from app_install_codes where hash = $1 and replace and by_store", JulOS.Links.LinkRules.Hash(second)));
        Assert.Equal(HttpStatusCode.OK, (await h.Links.InstallAsync(second, "https://cal.example.com")).Status);
        Assert.Equal(2L, await h.Links.ScalarAsync<long>("select generation from app_links where origin = 'https://cal.example.com'"));
    }

    [Fact]
    public async Task With_the_box_ticked_the_install_takes_a_foreign_link_back_itself_and_goes_on()
    {
        await using var h = await StoreHost.StartAsync();
        await h.Links.ConnectAsync("signin,tools");          // on the consent page, for https://todo.example.com
        var job = StoreHost.JobIdOf(await h.PostAsync(Todo, ("host", "todo.example.com"), ("reach", "home"), ("replace_link", "1")));
        Assert.Equal(1, await h.Links.CountAsync("select count(*) from store_installs where id = $1", job));
        Assert.Equal(1, await h.Links.CountAsync("select count(*) from connected_apps where origin = 'https://todo.example.com' and key_hash is null and revoked_at is not null"));
        Assert.Equal(1, await h.Links.CountAsync("select count(*) from account_audit where event = 'connect.revoke'"));
        Assert.Equal(1, await h.Links.CountAsync("select count(*) from app_install_codes where by_store and not replace"));
        Assert.Equal(HttpStatusCode.OK, (await h.Links.InstallAsync(h.SentCode(), "https://todo.example.com")).Status);
    }

    [Fact]
    public async Task An_uninstall_that_succeeded_takes_the_link_back_blocks_the_sign_in_and_asks_the_docker_app()
    {
        await using var h = await StoreHost.StartAsync();
        StoreHost.JobIdOf(await h.PostAsync(Todo, ("host", "todo.example.com"), ("reach", "home")));
        var (status, body) = await h.Links.InstallAsync(h.SentCode());
        Assert.Equal(HttpStatusCode.OK, status);
        h.Docker.Jobs.Values.Single().Outcome = "ok";
        await h.PollAsync();
        h.Docker.Installed.Add("todo");
        var clientId = body.GetProperty("signin").GetProperty("clientId").GetString();
        Assert.True(await h.Links.ScalarAsync<bool>("select enabled from oidc_apps where client_id = $1", clientId!));

        Assert.Contains("Remove", (await h.GetAsync("/store/todo/uninstall")).Html);
        var uninstall = await h.PostAsync("/store/todo/uninstall");
        var job = StoreHost.JobIdOf(uninstall);

        Assert.Equal(1, await h.Links.CountAsync("select count(*) from connected_apps where origin = 'https://todo.example.com' and key_hash is not null and revoked_at is null"));          // SD-06: accepted is not done, the link stays
        Assert.True(await h.Links.ScalarAsync<bool>("select enabled from oidc_apps where client_id = $1", clientId!));
        h.Docker.Jobs.Values.Last().Outcome = "ok";
        await h.PollAsync();
        Assert.Equal(1, await h.Links.CountAsync("select count(*) from connected_apps where origin = 'https://todo.example.com' and key_hash is null and revoked_at is not null"));
        Assert.False(await h.Links.ScalarAsync<bool>("select enabled from oidc_apps where client_id = $1", clientId!));
        var asked = h.Docker.Requests.Last(r => r.Path.EndsWith("/uninstalls", StringComparison.Ordinal));
        Assert.Equal("todo", asked.Body.GetProperty("app").GetString());
        Assert.Equal("uninstall", await h.Links.ScalarAsync<string>("select kind from store_installs where id = $1", job));
    }

    [Fact]
    public async Task An_uninstall_that_left_data_is_a_success_takes_the_link_back_and_shows_what_stayed_as_text()
    {
        await using var h = await StoreHost.StartAsync();
        StoreHost.JobIdOf(await h.PostAsync(Todo, ("host", "todo.example.com"), ("reach", "home")));
        Assert.Equal(HttpStatusCode.OK, (await h.Links.InstallAsync(h.SentCode())).Status);
        h.Docker.Jobs.Values.Single().Outcome = "ok";
        await h.PollAsync();
        h.Docker.Installed.Add("todo");
        var job = StoreHost.JobIdOf(await h.PostAsync("/store/todo/uninstall"));
        var fake = h.Docker.Jobs.Values.Last();
        fake.Outcome = "data_left";
        fake.Kept = new object[] { "database todo", "<script>alert(1)</script>", 5, "", new string('x', 300), "volume todo-data" }.Concat(Enumerable.Range(0, 30).Select(i => (object)("extra " + i))).ToArray();
        await h.PollAsync();

        Assert.Equal("done", await h.Links.ScalarAsync<string>("select state from store_installs where id = $1", job));          // a success, not a failure
        Assert.Equal(1, await h.Links.CountAsync("select count(*) from connected_apps where origin = 'https://todo.example.com' and key_hash is null and revoked_at is not null"));          // the link is taken back as for a successful one
        var kept = await h.Links.ScalarAsync<string[]>("select kept from store_installs where id = $1", job);
        Assert.Equal(StoreRules.MaxKept, kept.Length);
        Assert.Equal(["database todo", "<script>alert(1)</script>", new string('x', StoreRules.MaxKeptLength), "volume todo-data"], kept[..4]);          // a number and an empty text are left out, a long one is cut

        var page = (await h.GetAsync("/store/installs/" + job)).Html;
        Assert.Contains("The app is removed; this data stayed: database todo, &lt;script&gt;alert(1)&lt;/script&gt;", page);
        Assert.DoesNotContain("<script>alert(1)", page);          // text, never markup
        Assert.DoesNotContain("extra 25", page);

        // a docker app that sends no list, or something else: none, never a failure
        Assert.Empty(StoreRules.KeptOf(System.Text.Json.JsonDocument.Parse("""{"kept":"database"}""").RootElement));
        Assert.Empty(StoreRules.KeptOf(System.Text.Json.JsonDocument.Parse("""{"outcome":"ok"}""").RootElement));
        Assert.True(StoreRules.Succeeded("data_left"));
    }

    [Fact]
    public void The_words_of_data_left_are_in_both_languages()
    {
        var texts = Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", "..", "src", "JulOS", "Texts");
        Assert.Contains(File.ReadAllLines(Path.Combine(texts, "de.txt")), l => l == "store.done.data_left = Die App ist entfernt; diese Daten sind geblieben: {kept}");
        Assert.Contains(File.ReadAllLines(Path.Combine(texts, "en.txt")), l => l == "store.done.data_left = The app is removed; this data stayed: {kept}");
    }

    [Fact]
    public async Task When_the_docker_app_refuses_the_uninstall_the_link_stays()
    {
        await using var h = await StoreHost.StartAsync();
        StoreHost.JobIdOf(await h.PostAsync(Todo, ("host", "todo.example.com"), ("reach", "home")));
        await h.Links.InstallAsync(h.SentCode());
        h.Docker.Jobs.Values.Single().Outcome = "ok";
        await h.PollAsync();
        Assert.Single(h.Links.Ai.Entries);
        h.Docker.RefuseUninstall = "not_installed";
        var refused = await h.PostAsync("/store/todo/uninstall");
        Assert.Equal(HttpStatusCode.UnprocessableEntity, refused.Status);
        Assert.Contains("not installed by the docker app", refused.Html);
        Assert.Equal(1, await h.Links.CountAsync("select count(*) from connected_apps where origin = 'https://todo.example.com' and key_hash is not null and revoked_at is null"));
        Assert.Equal(0, await h.Links.CountAsync("select count(*) from store_installs where kind = 'uninstall'"));          // no row of a job that was never started
        Assert.Single(h.Links.Ai.Entries);          // SD-01: the docker app is asked first, so the entry at the AI app (an outbound delete no rollback undoes) is still there
    }

    [Fact]
    public async Task An_uninstall_asks_the_docker_app_before_it_takes_the_entry_at_the_AI_app_away()
    {
        await using var h = await StoreHost.StartAsync();
        StoreHost.JobIdOf(await h.PostAsync(Todo, ("host", "todo.example.com"), ("reach", "home")));
        await h.Links.InstallAsync(h.SentCode());
        h.Docker.Jobs.Values.Single().Outcome = "ok";
        await h.PollAsync();
        var asked = false;
        h.Docker.OnUninstall = () => { Assert.Single(h.Links.Ai.Entries); asked = true; };          // at the moment of the question the entry is still there
        StoreHost.JobIdOf(await h.PostAsync("/store/todo/uninstall"));
        Assert.True(asked);
        Assert.Single(h.Links.Ai.Entries);          // SD-06: and after the question too, until the job has succeeded
        h.Docker.Jobs.Values.Last().Outcome = "ok";
        await h.PollAsync();
        Assert.Empty(h.Links.Ai.Entries);
    }

    [Fact]
    public async Task An_uninstall_does_not_take_back_the_link_of_another_app_that_lives_at_the_old_address()
    {
        await using var h = await StoreHost.StartAsync();
        StoreHost.JobIdOf(await h.PostAsync(Todo, ("host", "todo.example.com"), ("reach", "home")));
        await h.Links.InstallAsync(h.SentCode());
        h.Docker.Jobs.Values.Single().Outcome = "ok";
        await h.PollAsync();
        await h.Links.Centre.Data.ExecAsync("update app_links set app_id = 'other' where origin = 'https://todo.example.com'", CancellationToken.None);          // another app now answers at that address
        StoreHost.JobIdOf(await h.PostAsync("/store/todo/uninstall"));
        h.Docker.Jobs.Values.Last().Outcome = "ok";
        await h.PollAsync();
        Assert.Equal(1, await h.Links.CountAsync("select count(*) from connected_apps where origin = 'https://todo.example.com' and key_hash is not null and revoked_at is null"));
        Assert.Single(h.Links.Ai.Entries);
    }

    [Fact]
    public async Task A_reinstall_asks_for_a_replace_without_a_link_and_keeps_the_app_linked()
    {
        await using var h = await StoreHost.StartAsync();
        StoreHost.JobIdOf(await h.PostAsync(Todo, ("host", "todo.example.com"), ("reach", "home")));
        await h.Links.InstallAsync(h.SentCode());
        h.Docker.Jobs.Values.Single().Outcome = "ok";
        await h.PollAsync();
        h.Docker.Installed.Add("todo");
        Assert.Contains("Repair", (await h.GetAsync(Todo)).Html);          // an installed app's page offers the two other steps

        var job = StoreHost.JobIdOf(await h.PostAsync("/store/todo/reinstall"));
        var asked = h.Docker.Requests.Last(r => r.Path.EndsWith("/installs", StringComparison.Ordinal) && r.Method == HttpMethod.Post);
        Assert.True(asked.Body.GetProperty("replace").GetBoolean());
        Assert.False(asked.Body.TryGetProperty("hubLink", out _));
        Assert.Equal("reinstall", await h.Links.ScalarAsync<string>("select kind from store_installs where id = $1", job));
        Assert.Equal(1, await h.Links.CountAsync("select count(*) from connected_apps where origin = 'https://todo.example.com' and key_hash is not null and revoked_at is null"));
        Assert.Equal(0, await h.Links.CountAsync("select count(*) from app_install_codes where used_at is null"));          // a reinstall makes no code
    }

    [Fact]
    public async Task An_app_keeps_its_linked_mark_in_the_list_after_a_reinstall_and_loses_it_after_an_uninstall()
    {
        await using var h = await StoreHost.StartAsync();
        StoreHost.JobIdOf(await h.PostAsync(Todo, ("host", "todo.example.com"), ("reach", "home")));
        await h.Links.InstallAsync(h.SentCode());
        h.Docker.Jobs.Values.Single().Outcome = "ok";
        await h.PollAsync();
        h.Docker.Installed.Add("todo");
        async Task<bool> ConnectKey() => (await h.GetAsync("/store")).Html.Contains("/store/todo/connect", StringComparison.Ordinal);          // the key, or the line of the "⋮" when Open stands there
        Assert.False(await ConnectKey());          // linked

        StoreHost.JobIdOf(await h.PostAsync("/store/todo/reinstall"));
        Assert.False(await ConnectKey());          // SD-02: the newest row is a reinstall, the link is untouched

        h.Docker.Jobs.Values.Last().Outcome = "ok";
        await h.PollAsync();
        StoreHost.JobIdOf(await h.PostAsync("/store/todo/uninstall"));
        h.Docker.Jobs.Values.Last().Outcome = "ok";
        await h.PollAsync();
        Assert.True(await ConnectKey());
    }

    [Fact]
    public async Task The_catalog_summary_and_symbol_are_read_tolerantly()
    {
        await using var h = await StoreHost.StartAsync();
        h.Docker.Extras["todo"] = new() { ["summary"] = new { de = "Aufgaben im Blick", en = "Tasks at a glance" }, ["symbol"] = "check" };
        h.Docker.Extras["notes"] = new() { ["summary"] = new { de = new string('x', 121), en = "Short notes" }, ["symbol"] = "Not A Symbol" };          // too long de falls back to en; a bad symbol is none
        h.Docker.Extras["old"] = new() { ["summary"] = 5, ["symbol"] = 7 };          // wrong types: nothing, no failure
        var html = (await h.GetAsync("/store")).Html;
        Assert.Contains("Tasks at a glance", html);
        Assert.Contains("Short notes", html);
        Assert.DoesNotContain(new string('x', 121), html);
        Assert.DoesNotContain("Not A Symbol", html);
        Assert.Contains("Old thing", html);          // the app is still listed
        h.Docker.Extras["todo"] = new() { ["summary"] = new { de = "", en = new string('y', 121) } };          // no language usable: no summary at all
        Assert.DoesNotContain("yyyy", (await h.GetAsync("/store")).Html);
    }

    [Fact]
    public async Task The_store_page_is_shelves_with_one_key_each_Open_for_an_installed_app_Install_for_an_available_one_none_for_a_blocked_one()
    {
        await using var h = await StoreHost.StartAsync();
        h.Docker.Extras["todo"] = new() { ["summary"] = new { en = "Tasks at a glance" } };
        h.Docker.SystemApps.Add("notes");
        StoreHost.JobIdOf(await h.PostAsync(Todo, ("host", "todo.example.com"), ("reach", "home")));
        await h.Links.InstallAsync(h.SentCode());
        h.Docker.Jobs.Values.Single().Outcome = "ok";
        await h.PollAsync();
        h.Docker.Installed.Add("todo");
        var html = (await h.GetAsync("/store")).Html;
        Assert.Contains("as-well", html);
        Assert.Contains("Tasks at a glance", html);
        Assert.Contains("href=\"https://todo.example.com\"", html);          // Open: the origin of the install
        Assert.Contains("noopener", html);
        Assert.Contains("History", (await h.GetAsync("/store/admin")).Html);          // the history stands on the administration
        // the name leads to the app's page, the button of an app that is not installed goes there too (a system app as well, decision 117); a blocked one and an installed one have only the name
        static int Links(string page, string app) => System.Text.RegularExpressions.Regex.Matches(page, "href=\"/store/" + app + "/install\"").Count;
        Assert.Equal(3, Links(html, "notes"));          // a system app that is not installed: the name and "Details" (key and line of the "⋯"), its Install is a form (a tap)
        Assert.Contains("action=\"/store/notes/install\"", html);
        Assert.Equal(3, Links(html, "old"));          // a blocked app: the name and "Details"
        Assert.Equal(1, Links(html, "todo"));

        // taken away: no Open for the app any more
        h.Docker.Installed.Remove("todo");
        Assert.DoesNotContain("href=\"https://todo.example.com\"", (await h.GetAsync("/store")).Html);
    }


    [Theory]
    [InlineData("active", "active")]
    [InlineData("cert_pending", "pending")]
    [InlineData("asked", "pending")]
    [InlineData("refused:rate_limited", "refused")]
    [InlineData("whatever the server says", null)]
    [InlineData(null, null)]
    public void An_address_state_is_one_of_our_words_or_nothing(string? state, string? word) => Assert.Equal(word, StoreRules.AddressWord(state));

    [Fact]
    public async Task The_progress_page_names_the_kind_and_the_address_state_in_our_words_and_shows_no_text_of_the_docker_app()
    {
        await using var h = await StoreHost.StartAsync();
        var id = StoreHost.JobIdOf(await h.PostAsync(Todo, ("host", "todo.example.com"), ("reach", "home")));
        var job = h.Docker.Jobs.Values.Single();
        (job.Outcome, job.Address, job.AddressState) = ("ok", "https://todo.example.com", "cert_pending");
        job.Warnings = ["Free words of the outside server"];
        job.Detail = "Free detail of the outside server";
        await h.PollAsync();
        var page = (await h.GetAsync("/store/installs/" + id)).Html;
        Assert.Contains("Install: Todo", page);
        Assert.Contains("Waiting for the certificate", page);
        Assert.DoesNotContain("cert_pending", page);
        Assert.DoesNotContain("Free words of the outside server", page);
        Assert.DoesNotContain("Free detail of the outside server", page);
        Assert.Contains("1 warning(s)", page);
        var blocked = (await h.GetAsync("/store/old/install")).Html;          // the reason of a blocked app is the docker app's own words
        Assert.Contains("does not install this app now", blocked);
        Assert.DoesNotContain("vetoed", blocked);
    }

    [Fact]
    public async Task A_failed_uninstall_and_a_failed_reinstall_are_not_said_to_be_taken_back_by_the_docker_app()
    {
        await using var h = await StoreHost.StartAsync();
        StoreHost.JobIdOf(await h.PostAsync(Todo, ("host", "todo.example.com"), ("reach", "home")));
        await h.Links.InstallAsync(h.SentCode());
        h.Docker.Jobs.Values.Single().Outcome = "ok";
        await h.PollAsync();
        h.Docker.Installed.Add("todo");
        var again = StoreHost.JobIdOf(await h.PostAsync("/store/todo/reinstall"));
        h.Docker.Jobs.Values.Last().Outcome = "failed";
        await h.PollAsync();
        var reinstall = (await h.GetAsync("/store/installs/" + again)).Html;
        Assert.Contains("stays linked to JulOS", reinstall);
        Assert.DoesNotContain("took the app back", reinstall);

        var gone = StoreHost.JobIdOf(await h.PostAsync("/store/todo/uninstall"));
        h.Docker.Jobs.Values.Last().Outcome = "failed";
        await h.PollAsync();
        var uninstall = (await h.GetAsync("/store/installs/" + gone)).Html;
        Assert.Contains("link to JulOS stays", uninstall);
        Assert.DoesNotContain("took the app back", uninstall);
        Assert.Equal(1, await h.Links.CountAsync("select count(*) from connected_apps where origin = 'https://todo.example.com' and key_hash is not null and revoked_at is null"));          // SD-06: a failed uninstall keeps the link
        Assert.Single(h.Links.Ai.Entries);
    }

    [Fact]
    public async Task An_uninstall_that_times_out_keeps_the_link_and_a_job_waiting_for_an_answer_is_not_given_up_before_the_limit()
    {
        await using var h = await StoreHost.StartAsync();
        StoreHost.JobIdOf(await h.PostAsync(Todo, ("host", "todo.example.com"), ("reach", "home")));
        await h.Links.InstallAsync(h.SentCode());
        h.Docker.Jobs.Values.Single().Outcome = "ok";
        await h.PollAsync();
        h.Docker.Installed.Add("todo");
        var gone = StoreHost.JobIdOf(await h.PostAsync("/store/todo/uninstall"));
        h.Docker.Jobs.Values.Last().Question = "address";          // waits for a person, no outcome
        h.Links.Centre.Clock.Advance(TimeSpan.FromHours(2));
        await h.PollAsync();
        Assert.Equal("running", await h.Links.ScalarAsync<string>("select state from store_installs where id = $1", gone));
        h.Links.Centre.Clock.Advance(TimeSpan.FromHours(2));
        await h.PollAsync();
        Assert.Equal("timeout", await h.Links.ScalarAsync<string>("select outcome from store_installs where id = $1", gone));
        Assert.Equal(1, await h.Links.CountAsync("select count(*) from connected_apps where origin = 'https://todo.example.com' and key_hash is not null and revoked_at is null"));
    }

    [Fact]
    public async Task The_timeline_of_a_job_says_its_steps_while_it_runs_and_its_end_and_is_the_owners_alone()
    {
        await using var h = await StoreHost.StartAsync();
        var id = StoreHost.JobIdOf(await h.PostAsync(Todo, ("host", "todo.example.com"), ("reach", "home")));
        await h.PollAsync();
        var running = await h.GetAsync("/store/installs/" + id + "/timeline");
        Assert.Equal(HttpStatusCode.OK, running.Status);
        Assert.Contains("\"state\":\"running\"", running.Html);
        Assert.Contains("\"key\":\"setup\"", running.Html);
        Assert.DoesNotContain("Stack", running.Html);
        var page = (await h.GetAsync("/store/installs/" + id)).Html;          // the app's page carries the same steps
        Assert.Contains("b-steptimeline", page);
        // the page never asks the steps itself (that would read it again at the end): the live region around the card asks the card alone, which carries them too
        Assert.DoesNotContain("data-poll=", page);
        Assert.Contains("data-src=\"/store/installs/" + id.ToString("D") + "/card\"", page);
        Assert.Contains("b-steptimeline", (await h.GetAsync("/store/installs/" + id + "/card")).Html);
        h.Docker.Jobs.Values.Single().Outcome = "ok";
        await h.PollAsync();
        Assert.Contains("\"state\":\"done\"", (await h.GetAsync("/store/installs/" + id + "/timeline")).Html);
        Assert.Equal(HttpStatusCode.Forbidden, (await h.GetAsync("/store/installs/" + id + "/timeline", h.Member)).Status);
    }

    [Fact]
    public async Task Only_the_owner_gets_in_and_a_visit_never_changes_anything()
    {
        await using var h = await StoreHost.StartAsync();
        foreach (var path in new[] { "/store", Todo, "/store/todo/reinstall", "/store/todo/uninstall", "/store/settings", "/store/installs/" + Guid.NewGuid() })
            Assert.Equal(HttpStatusCode.Forbidden, (await h.GetAsync(path, h.Member)).Status);
        Assert.Equal(HttpStatusCode.Forbidden, (await h.Links.PostAsync(Todo, h.Member, OldInstall.MemberId, ("host", "todo.example.com"), ("reach", "home"))).Status);
        Assert.Equal(HttpStatusCode.Forbidden, (await h.Links.PostAsync("/store/todo/uninstall", h.Member, OldInstall.MemberId)).Status);
        Assert.Equal(0, await h.Links.CountAsync("select count(*) from store_installs"));
        Assert.DoesNotContain(h.Docker.Requests, r => r.Method == HttpMethod.Post);
        // nobody who is not signed in sees it either
        Assert.NotEqual(HttpStatusCode.OK, (await h.Links.GetAsync("/store", null)).Status);
        // the owner's visits are reads: the docker app was only asked
        await h.GetAsync("/store");
        await h.GetAsync(Todo);
        Assert.DoesNotContain(h.Docker.Requests, r => r.Method == HttpMethod.Post);
    }

    [Fact]
    public async Task An_install_asks_no_step_up_but_a_reinstall_and_an_uninstall_still_do()
    {
        await using var h = await StoreHost.StartAsync();
        var post = await h.Links.PostAsync(Todo, h.Owner, null, ("host", "todo.example.com"), ("reach", "home"));          // no proof: an install loses nothing, so it starts
        StoreHost.JobIdOf(post);
        Assert.Equal(1, await h.Links.CountAsync("select count(*) from app_install_codes"));
        h.Docker.Jobs.Values.Single().Outcome = "ok";
        await h.PollAsync();
        foreach (var path in new[] { "/store/todo/reinstall", "/store/todo/uninstall" })
        {
            var asked = await h.Links.PostAsync(path, h.Owner, null);          // these can lose data: the owner is asked
            Assert.True(ReallyKit.IsReally(asked.Status, asked.Html));
        }
        Assert.Single(h.Docker.Requests, r => r.Method == HttpMethod.Post);          // nothing but the install reached the docker app
    }

    [Fact]
    public async Task The_settings_are_the_owners_and_the_inner_address_goes_into_the_link()
    {
        await using var h = await StoreHost.StartAsync(connected: false);
        var page = await h.GetAsync("/store");
        Assert.Equal(HttpStatusCode.OK, page.Status);
        Assert.Contains("no docker app yet", page.Html);
        Assert.DoesNotContain(h.Docker.Requests, _ => true);

        var bad = await h.PostAsync("/store/admin", ("docker_origin", "docker.example.com/path"), ("hub_inner", ""));
        Assert.Equal(HttpStatusCode.UnprocessableEntity, bad.Status);
        Assert.Contains("is not an address", bad.Html);
        Assert.Equal(HttpStatusCode.SeeOther, (await h.PostAsync("/store/admin", ("docker_origin", StoreHost.DockerOrigin), ("hub_inner", "http://julos:8080"))).Status);
        // set, but JulOS holds no key for the docker app yet
        Assert.Contains("not connected to the docker app", (await h.GetAsync("/store")).Html);

        await h.ConnectDockerAsync();
        Assert.Contains("Todo", (await h.GetAsync("/store")).Html);
        StoreHost.JobIdOf(await h.PostAsync(Todo, ("host", "todo.example.com"), ("reach", "home")));
        var link = h.Docker.Requests.Last(r => r.Method == HttpMethod.Post).Body.GetProperty("hubLink");
        Assert.Equal("http://julos:8080", link.GetProperty("hubInner").GetString());

        // a connection without the scope install is no connection for the store
        await h.ConnectDockerAsync(["tools"]);
        Assert.Contains("not connected to the docker app", (await h.GetAsync("/store")).Html);
    }

    [Fact]
    public async Task A_key_the_docker_app_refuses_is_said_in_words_and_no_key_or_code_is_in_a_page_or_the_history()
    {
        await using var h = await StoreHost.StartAsync();
        h.Docker.AcceptedKey = "cak_another";
        var page = await h.GetAsync("/store");
        Assert.Contains("refuses the key of JulOS", page.Html);
        Assert.DoesNotContain(FakeDockerApp.Key, page.Html);
        h.Docker.AcceptedKey = FakeDockerApp.Key;
        StoreHost.JobIdOf(await h.PostAsync(Todo, ("host", "todo.example.com"), ("reach", "home")));
        var code = h.SentCode();
        var history = await h.Links.ScalarAsync<string>("select string_agg(coalesce(detail, ''), ' ') from account_audit where event like 'store.%'");
        Assert.Contains("store.install", await h.Links.ScalarAsync<string>("select string_agg(event, ' ') from account_audit"));
        Assert.DoesNotContain(code, history);
        Assert.DoesNotContain(FakeDockerApp.Key, history);
        Assert.DoesNotContain(code, new DockerHubLink("https://hub.example.com", code, null).ToString());
    }

    [Fact]
    public async Task The_origins_of_the_apps_are_the_live_links_the_store_still_has_and_the_enabled_sign_in_clients_each_once()
    {
        await using var h = await StoreHost.StartAsync();
        await h.Links.ConnectAsync("signin,tools");          // a link of the consent page: https://todo.example.com, with its sign-in client
        h.Docker.Catalog.Add(("calendar", "Calendar", "1.0.0", false, "home", 0, null));
        StoreHost.JobIdOf(await h.PostAsync("/store/calendar/install", ("host", "cal.example.com"), ("reach", "home")));
        h.Docker.Jobs.Values.Last().Outcome = "ok";
        await h.PollAsync();
        // an install that failed and one that was uninstalled again are no address of an app
        await h.Links.Centre.Data.ExecAsync("insert into store_installs (id, kind, app, label, origin, state, outcome, started_at) values ($1, 'install', 'broken', 'Broken', 'https://broken.example.com', 'done', 'failed', now()), ($2, 'install', 'gone', 'Gone', 'https://gone.example.com', 'done', 'ok', now() - interval '1 hour'), ($3, 'uninstall', 'gone', 'Gone', 'https://gone.example.com', 'done', 'ok', now())",
            CancellationToken.None, Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid());

        var origins = await h.OriginsAsync();
        Assert.Equal(["https://app.example.com", "https://cal.example.com", "https://todo.example.com"], origins);          // app.example.com: the enabled sign-in client of the test centre
    }

    // ---- one press: the button of the action is the confirmation (decision 465, AUTH-15, JulOS decision below) ----

    private static async Task<long> PressesAsync(StoreHost h, string purpose) =>
        await h.Links.CountAsync("select count(*) from account_audit where event = 'stepup.confirmed' and detail = '" + purpose + "'");

    [Fact]
    public async Task One_tap_of_Install_on_the_tile_runs_the_install_with_the_proposed_address_and_asks_nothing()
    {
        await using var h = await StoreHost.StartAsync();
        var (answer, page) = await h.TapAsync(Todo);          // no proof, no purpose, no address in the post
        var job = StoreHost.JobIdOf(answer);          // a redirect to the job, not to /confirm and not to a question
        Assert.DoesNotContain("_confirms", page.Substring(page.IndexOf("action=\"" + Todo + "\"", StringComparison.Ordinal), 400));
        var start = h.Docker.Requests.Last(r => r.Method == HttpMethod.Post && r.Path.EndsWith("/installs", StringComparison.Ordinal));
        Assert.Equal("todo.example.com", start.Body.GetProperty("host").GetString());          // Caddy's proposal
        Assert.Equal("internet", start.Body.GetProperty("reach").GetString());          // the safe default (decision 150): everywhere, behind the sign-in
        Assert.True(start.Body.GetProperty("protected").GetBoolean());
        Assert.Equal(0, await h.Links.CountAsync("select count(*) from account_audit where event = 'stepup.confirmed'"));
        Assert.Equal(1, await h.Links.CountAsync("select count(*) from store_installs where id = $1 and kind = 'install' and 'signin' = any(rights)", job));
    }

    private static async Task<StoreHost> InstalledAsync()
    {
        var h = await StoreHost.StartAsync();
        StoreHost.JobIdOf(await h.PostAsync(Todo, ("host", "todo.example.com"), ("reach", "home")));
        await h.Links.InstallAsync(h.SentCode());
        h.Docker.Jobs.Values.Single().Outcome = "ok";
        await h.PollAsync();
        h.Docker.Installed.Add("todo");
        return h;
    }

    [Fact]
    public async Task One_press_of_Reinstall_runs_the_step_without_a_confirm_page()
    {
        await using var h = await InstalledAsync();
        var (answer, purpose) = await h.PressAsync("/store/todo/reinstall");
        Assert.Equal(Reinstall.Purpose, purpose);
        Assert.Equal("reinstall", await h.Links.ScalarAsync<string>("select kind from store_installs where id = $1", StoreHost.JobIdOf(answer)));
        Assert.Equal(1, await PressesAsync(h, Reinstall.Purpose));
    }

    [Fact]
    public async Task One_press_of_Uninstall_runs_the_step_without_a_confirm_page()
    {
        await using var h = await InstalledAsync();
        var (answer, purpose) = await h.PressAsync("/store/todo/uninstall");
        Assert.Equal(UninstallApp.Purpose, purpose);
        Assert.Equal("uninstall", await h.Links.ScalarAsync<string>("select kind from store_installs where id = $1", StoreHost.JobIdOf(answer)));
        Assert.Equal(1, await PressesAsync(h, UninstallApp.Purpose));
    }

    [Fact]
    public async Task One_press_of_Save_saves_the_store_settings_without_a_confirm_page()
    {
        await using var h = await StoreHost.StartAsync(connected: false);
        var (answer, purpose) = await h.PressAsync("/store/admin", ("docker_origin", StoreHost.DockerOrigin), ("hub_inner", "http://julos:8080"));
        Assert.Equal(SetStoreSettings.Purpose, purpose);
        Assert.Equal(HttpStatusCode.SeeOther, answer.Status);
        Assert.Equal("/store/admin", answer.Location);
        Assert.Equal(1, await PressesAsync(h, SetStoreSettings.Purpose));
    }

    [Theory]
    [InlineData("julos", null, true)]
    [InlineData("docker-app", null, true)]
    [InlineData("caddy", null, true)]
    [InlineData("ai", null, true)]
    [InlineData("todo", null, false)]
    [InlineData("todo", true, true)]       // the docker app's mark wins
    [InlineData("caddy", false, false)]
    public void The_system_rule_takes_the_marks_of_the_docker_app_and_falls_back_to_the_four_ids(string app, bool? marked, bool expected) =>
        Assert.Equal(expected, StoreRules.IsSystem(app, marked));

    [Theory]
    [InlineData("/store/caddy/uninstall")]
    [InlineData("/store/caddy/reinstall")]
    public async Task JulOS_refuses_uninstall_and_reinstall_of_a_system_app_without_asking_the_docker_app(string path)
    {
        await using var h = await StoreHost.StartAsync();
        h.Docker.Catalog.Add(("caddy", "Caddy", "2.0.0", false, "home", 0, null));
        h.Docker.Installed.Add("caddy");
        var before = h.Docker.Requests.Count;
        var refused = await h.PostAsync(path);
        Assert.Equal(HttpStatusCode.UnprocessableEntity, refused.Status);
        Assert.DoesNotContain(h.Docker.Requests.Skip(before), r => r.Method == HttpMethod.Post);
    }

    [Fact]
    public async Task The_refusal_system_app_of_the_docker_app_gets_the_same_code()
    {
        await using var h = await StoreHost.StartAsync();
        h.Docker.Catalog.Add(("extra", "Extra", "1.0.0", false, "home", 0, null));
        h.Docker.Installed.Add("extra");
        h.Docker.RefuseUninstall = "system_app";
        var refused = await h.PostAsync("/store/extra/uninstall");
        Assert.Equal(HttpStatusCode.UnprocessableEntity, refused.Status);
        Assert.Contains("only updated", refused.Html);
    }

    [Fact]
    public async Task The_store_marks_a_system_app_and_offers_it_no_uninstall_and_no_reinstall_with_or_without_the_field()
    {
        foreach (var sends in new[] { true, false })
        {
            await using var h = await StoreHost.StartAsync();
            h.Docker.SendSystemField = sends;
            h.Docker.Catalog.Add(("caddy", "Caddy", "2.0.0", false, "home", 0, null));
            h.Docker.Installed.UnionWith(["caddy", "todo"]);
            if (sends) h.Docker.SystemApps.Add("caddy");
            var list = (await h.GetAsync("/store")).Html;
            Assert.Contains("System", list);
            Assert.DoesNotContain("/store/caddy/uninstall", list);
            Assert.DoesNotContain("/store/caddy/reinstall", list);
            Assert.Contains("/store/todo/uninstall", (await h.GetAsync("/store/todo/install")).Html);        // a plain app keeps its buttons on its own page (decision 116)
            var page = (await h.GetAsync("/store/caddy/install")).Html;
            Assert.DoesNotContain("/store/caddy/uninstall", page);
            Assert.DoesNotContain("/store/caddy/reinstall", page);
        }
    }

    // ---- decision 140: move a link with one tap ----

    private static async Task<StoreHost> LinkedTodoAsync()
    {
        var h = await StoreHost.StartAsync();
        h.Docker.Installed.Add("todo");
        await h.Links.ConnectAsync("signin,tools");          // on the consent page: todo, https://todo.example.com
        return h;
    }

    [Fact]
    public async Task A_linked_app_with_a_typed_other_address_gets_a_connect_for_that_origin_and_the_old_link_stays_live_until_the_new_one_is_made()
    {
        await using var h = await LinkedTodoAsync();
        var page = (await h.GetAsync("/store/todo/connect")).Html;
        Assert.Contains("linked to JulOS already", page);
        Assert.Contains("Type another address to move the link there; the app restarts briefly", page);
        Assert.Contains("name=\"host\"", page);
        Assert.DoesNotContain("value=\"todo.example.com\"", page);          // the field starts empty

        var job = StoreHost.JobIdOf(await h.PostAsync("/store/todo/connect", ("host", "app.example.com"), ("reach", "home")));
        Assert.Equal("app.example.com", h.Docker.Requests.Last(r => r.Method == HttpMethod.Post).Body.GetProperty("host").GetString());
        Assert.Equal(1, await h.Links.CountAsync("select count(*) from store_installs where kind = 'connect' and origin = 'https://app.example.com'"));
        Assert.Equal(1, await h.Links.CountAsync("select count(*) from app_install_codes"));
        Assert.Equal(1, await h.Links.CountAsync("select count(*) from connected_apps where origin = 'https://todo.example.com' and key_hash is not null and revoked_at is null"));          // the old link is left alone
        Assert.NotEqual(Guid.Empty, job);

        // the new link is made: both are of the same app, the older one is ended by the store's hook and is the "replaced" one of Diagnose
        Assert.Equal(HttpStatusCode.OK, (await h.Links.InstallAsync(h.SentCode(), "https://app.example.com")).Status);
        Assert.Equal(1, await h.Links.CountAsync("select count(*) from connected_apps where origin = 'https://app.example.com' and key_hash is not null and revoked_at is null"));
        Assert.Equal(0, await h.Links.CountAsync("select count(*) from connected_apps where origin = 'https://todo.example.com' and key_hash is not null and revoked_at is null"));
    }

    [Fact]
    public async Task A_linked_app_with_the_same_address_typed_or_none_is_still_linked_already()
    {
        await using var h = await LinkedTodoAsync();
        Assert.Equal(HttpStatusCode.UnprocessableEntity, (await h.PostAsync("/store/todo/connect", ("host", "todo.example.com"), ("reach", "home"))).Status);
        Assert.Equal(HttpStatusCode.UnprocessableEntity, (await h.PostAsync("/store/todo/connect", ("quick", "1"))).Status);
        Assert.Equal(0, await h.Links.CountAsync("select count(*) from app_install_codes"));
        Assert.DoesNotContain(h.Docker.Requests, r => r.Method == HttpMethod.Post);
    }

    [Fact]
    public async Task Moving_a_link_never_goes_to_an_own_address()
    {
        await using var h = await LinkedTodoAsync();
        var own = await h.PostAsync("/store/todo/connect", ("host", new Uri(StoreHost.DockerOrigin).Host), ("reach", "home"));
        Assert.Equal(HttpStatusCode.UnprocessableEntity, own.Status);
        Assert.Equal(0, await h.Links.CountAsync("select count(*) from app_install_codes"));
        Assert.DoesNotContain(h.Docker.Requests, r => r.Method == HttpMethod.Post);
    }
}

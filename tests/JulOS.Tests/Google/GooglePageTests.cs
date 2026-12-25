using System.Net;
using System.Text;
using System.Text.Json;
using Base.Accounts;
using Base.Data;
using JulOS.Google;
using JulOS.Links;
using JulOS.Tests.Import;
using JulOS.Tests.Store;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;

namespace JulOS.Tests.Google;

/// <summary>
/// The owner's Google page with the store behind it: the three states (no client, client and apps that lack it, every app has it), the one tap that gives only the right <c>google</c>, "Allow all" with a failure said at its app, and the words of the store. Every address, key, id and secret is made up (SEC-06).
/// </summary>
public class GooglePageTests
{
    private const string Todo = "https://todo.example.com", Notes = "https://notes.example.com";

    private static byte[] ClientFile() => Encoding.UTF8.GetBytes(JsonSerializer.Serialize(new { web = new { client_id = "123456789-throwaway.apps.example.com", client_secret = "GOCSPX-throwaway-secret-0123456789", redirect_uris = new[] { OldInstall.IssuerAddress + "/outside/google/callback" } } }));

    /// <summary>A store with Todo and Notes installed and linked by it (the plain rights only), both declaring google; Todo declares the agents too.</summary>
    private static async Task<StoreHost> StartAsync()
    {
        var h = await StoreHost.StartAsync();
        h.Docker.Extras["todo"] = new() { ["hubScopes"] = new[] { "google", "agent" } };
        h.Docker.Extras["notes"] = new() { ["hubScopes"] = new[] { "google" } };
        foreach (var (app, origin) in new[] { ("todo", Todo), ("notes", Notes) })
        {
            StoreHost.JobIdOf(await h.PostAsync("/store/" + app + "/install", ("host", origin["https://".Length..]), ("reach", "home")));
            Assert.Equal(HttpStatusCode.OK, (await h.Links.InstallAsync(h.SentCode(), origin)).Status);
            h.Docker.Installed.Add(app);
            h.Docker.Addresses[app] = origin;
        }
        await h.Links.Centre.Data.ExecAsync("update store_installs set state = 'done', finished_at = now() - interval '1 day'", CancellationToken.None);          // the installs are long over: the keys are the ones of an installed app
        await h.Links.Centre.Data.ExecAsync("update connected_apps set scopes = array_remove(array_remove(scopes, 'google'), 'agent') where origin in ($1, $2)", CancellationToken.None, Todo, Notes);
        return h;
    }

    private static Task<string[]> ScopesAsync(StoreHost h, string origin) => h.Links.ScalarAsync<string[]>("select scopes from connected_apps where origin = $1", origin)!;

    private static async Task<string> PageAsync(StoreHost h) => (await h.GetAsync(GooglePage.Address)).Html.Replace("<wbr>", "");

    [Fact]
    public async Task The_three_states_and_every_app_has_it()
    {
        await using var h = await StartAsync();
        var none = await PageAsync(h);
        Assert.Contains("Set up Google", none);
        Assert.Contains("5. Drop the file here", none);
        Assert.DoesNotContain("Your apps", none);

        var saved = await h.Links.UploadAsync(GooglePage.Address, h.Owner, ClientFile());
        Assert.Equal(HttpStatusCode.SeeOther, saved.Status);
        var apps = await PageAsync(h);
        Assert.Contains("Google is set up. Now give your apps Google.", apps);
        Assert.True(apps.IndexOf("Client ID", StringComparison.Ordinal) > apps.IndexOf("Change or remove", StringComparison.Ordinal));          // the id stands in the fold
        Assert.Contains("Your apps", apps);
        Assert.Contains("Allow all", apps);
        Assert.DoesNotContain("All set.", apps);
        Assert.DoesNotContain("5. Drop the file here", apps);
        Assert.DoesNotContain("throwaway-secret", apps);

        Assert.Equal(HttpStatusCode.SeeOther, (await h.PostAsync(GooglePage.Address, ("do", "grant_all"))).Status);
        var done = await PageAsync(h);
        Assert.Contains("All set. Open an app and connect your Google account there.", done);
        Assert.Contains("Uses Google Tasks", done);          // To-Do
        Assert.Equal(2, done.Split("Uses Google").Length - 1);
        Assert.DoesNotContain("Allow all", done);
        Assert.DoesNotContain("Google is set up.", done);          // one line at the top
    }

    [Fact]
    public async Task Each_app_names_the_interface_it_needs_with_its_page_and_an_unknown_app_names_none()
    {
        await using var h = await StartAsync();
        var setup = await PageAsync(h);
        Assert.Contains("https://console.cloud.google.com/apis/library/tasks.googleapis.com", setup);          // To-Do is installed
        Assert.Contains("For other apps later:", setup);
        Assert.Contains("apis/library/drive.googleapis.com", setup);

        await h.Links.UploadAsync(GooglePage.Address, h.Owner, ClientFile());
        var apps = await PageAsync(h);
        Assert.Contains("Needs Google Tasks", apps);
        Assert.Contains("Switch on at Google", apps);
        Assert.Equal(2, apps.Split("apis/library/tasks.googleapis.com").Length - 1);          // one action written as the second key of a wide row and as the line of the "⋯" of a narrow one (RowKeys)
        Assert.Contains("class=\"rks\"", apps);
        Assert.DoesNotContain("class=\"only-", apps);
        await h.PostAsync(GooglePage.Address, ("do", "grant_all"));
        var after = await PageAsync(h);
        Assert.Equal(2, after.Split("apis/library/tasks.googleapis.com").Length - 1);          // with the right "Open" is the main key and the page at Google the second
        Assert.DoesNotContain("apis/library/drive.googleapis.com", apps);          // Notes is unknown: it shows nothing
        Assert.Null(GoogleInterfaces.For("notes"));
        Assert.Equal("drive.googleapis.com", GoogleInterfaces.For("files")!.Api);
    }

    [Fact]
    public async Task An_app_is_named_as_its_store_entry_names_it_matched_by_the_id_of_its_link()
    {
        await using var h = await StartAsync();
        h.Docker.Extras["todo"]["labels"] = new { de = "Aufgaben", en = "Tasks of the store" };
        await h.Links.UploadAsync(GooglePage.Address, h.Owner, ClientFile());
        await h.Links.Centre.Data.ExecAsync("update connected_apps set name = 'Todo by hand' where origin = $1", CancellationToken.None, Todo);

        var page = await PageAsync(h);

        Assert.Contains("Tasks of the store", page);          // the link holds the id "todo", so the entry is the app's
        Assert.DoesNotContain("Todo by hand", page);
    }

    [Fact]
    public async Task The_tap_gives_the_right_google_and_no_other_with_one_history_line_per_app()
    {
        await using var h = await StartAsync();
        await h.Links.UploadAsync(GooglePage.Address, h.Owner, ClientFile());
        var before = await ScopesAsync(h, Todo);

        var answer = await h.PostAsync(GooglePage.Address, ("do", "grant"), ("app", "todo"));

        Assert.Equal(HttpStatusCode.SeeOther, answer.Status);
        Assert.Equal(before.Append("google").Order(), (await ScopesAsync(h, Todo)).Order());          // the agents it declares too stay with the owner
        Assert.DoesNotContain("google", await ScopesAsync(h, Notes));
        Assert.Equal(1, await h.Links.CountAsync("select count(*) from account_audit where event = 'store.grant' and detail like 'todo %rights=google'"));
    }

    [Fact]
    public async Task An_app_that_does_not_declare_google_is_refused_and_a_member_gets_403()
    {
        await using var h = await StartAsync();
        h.Docker.Extras["notes"] = new() { ["hubScopes"] = new[] { "agent" } };
        await h.Links.UploadAsync(GooglePage.Address, h.Owner, ClientFile());
        var before = await ScopesAsync(h, Notes);

        var refused = await h.PostAsync(GooglePage.Address, ("do", "grant"), ("app", "notes"));
        Assert.NotEqual(HttpStatusCode.SeeOther, refused.Status);
        Assert.Contains("does not say that it needs this right", refused.Html);

        var member = await h.Links.PostAsync(GooglePage.Address, h.Member, OldInstall.MemberId, ("do", "grant"), ("app", "todo"));
        Assert.Equal(HttpStatusCode.Forbidden, member.Status);
        Assert.Equal(before, await ScopesAsync(h, Notes));
        Assert.DoesNotContain("google", await ScopesAsync(h, Todo));
        Assert.Equal(0, await h.Links.CountAsync("select count(*) from account_audit where event = 'store.grant'"));
    }

    [Fact]
    public async Task Grant_all_goes_on_past_an_app_that_fails_and_says_it_at_that_app()
    {
        await using var h = await StartAsync();
        await h.Links.UploadAsync(GooglePage.Address, h.Owner, ClientFile());
        // the database refuses the change of Notes' link: its own transaction fails, the one of Todo stands
        await h.Links.Centre.Data.ExecAsync("create function refuse_notes() returns trigger language plpgsql as $f$ begin if new.origin = 'https://notes.example.com' then raise exception 'refused by the test'; end if; return new; end $f$", CancellationToken.None);
        await h.Links.Centre.Data.ExecAsync("create trigger refuse_notes before update on connected_apps for each row execute function refuse_notes()", CancellationToken.None);

        var answer = await h.PostAsync(GooglePage.Address, ("do", "grant_all"));

        Assert.NotEqual(HttpStatusCode.SeeOther, answer.Status);
        Assert.Contains("row wrap danger", answer.Html);
        Assert.Contains("google", await ScopesAsync(h, Todo));
        Assert.DoesNotContain("google", await ScopesAsync(h, Notes));
        Assert.Contains("Uses Google", answer.Html);
        Assert.Contains("value=\"notes\"", answer.Html);
    }

    [Fact]
    public async Task An_installed_app_that_is_not_connected_through_the_store_is_one_quiet_line_and_no_key()
    {
        await using var h = await StartAsync();
        h.Docker.Addresses["notes"] = "https://elsewhere.example.com";
        await h.Links.UploadAsync(GooglePage.Address, h.Owner, ClientFile());

        var page = await PageAsync(h);

        Assert.Contains("Not reachable yet", page);
        Assert.Contains("href=\"/store/notes/install\"", page);
        Assert.DoesNotContain("name=\"app\" value=\"notes\"", page);
    }

    [Fact]
    public async Task A_file_without_the_address_shows_one_amber_card_with_the_drop_and_no_green_line()
    {
        await using var h = await StartAsync();
        var file = Encoding.UTF8.GetBytes(JsonSerializer.Serialize(new { web = new { client_id = "123456789-throwaway.apps.example.com", client_secret = "GOCSPX-throwaway-secret-0123456789" } }));
        await h.Links.UploadAsync(GooglePage.Address, h.Owner, file);

        var page = await PageAsync(h);

        Assert.DoesNotContain("Google is set up", page);
        Assert.Contains("An address is missing at Google", page);
        Assert.Contains("https://console.cloud.google.com/auth/clients\"", page);
        Assert.Contains("Open at Google", page);
        Assert.Equal(1, page.Split("type=\"file\"").Length - 1);          // the drop stands open in the card, not in the fold
        Assert.True(page.IndexOf("type=\"file\"", StringComparison.Ordinal) < page.IndexOf("Your apps", StringComparison.Ordinal));
        Assert.Contains("value=\"todo\"", page);          // the keys of the list work
    }

    [Fact]
    public async Task Google_disconnect_is_offered_only_with_a_client_and_an_app_that_holds_the_right()
    {
        await using var h = await StartAsync();
        var desk = h.Links.Centre.Kit.App.Services.GetRequiredService<JulOS.Desktop.DeskMemory>();
        var db = h.Links.Centre.Kit.App.Services.GetRequiredService<NpgsqlDataSource>();
        async Task<bool> OfferedAsync()
        {
            await desk.LoadAsync(db, CancellationToken.None);
            return (await h.GetAsync("/settings")).Html.Contains("href=\"/settings/google/disconnect\"", StringComparison.Ordinal);
        }
        Assert.False(await OfferedAsync());
        await h.Links.UploadAsync(GooglePage.Address, h.Owner, ClientFile());
        Assert.False(await OfferedAsync());          // a client, but no app has the right
        await h.PostAsync(GooglePage.Address, ("do", "grant"), ("app", "todo"));
        Assert.True(await OfferedAsync());
        await h.PostAsync(RemoveGooglePage.Address);
        Assert.False(await OfferedAsync());
    }

    [Fact]
    public async Task Removing_asks_first_and_names_the_apps_that_use_google()
    {
        await using var h = await StartAsync();
        await h.Links.UploadAsync(GooglePage.Address, h.Owner, ClientFile());
        await h.PostAsync(GooglePage.Address, ("do", "grant_all"));
        var page = await PageAsync(h);
        Assert.Contains("href=\"/settings/google/remove\"", page);
        Assert.Contains("new client ID", page);          // said before a file is sent, above the drop

        var ask = (await h.GetAsync(RemoveGooglePage.Address)).Html;
        Assert.Contains("can then no longer sync with Google", ask);
        Assert.Contains("Using Google now:", ask);
        Assert.Equal(1, await h.Links.CountAsync("select count(*) from google_client"));

        Assert.Equal(HttpStatusCode.SeeOther, (await h.PostAsync(RemoveGooglePage.Address)).Status);
        Assert.Equal(0, await h.Links.CountAsync("select count(*) from google_client"));
    }

    /// <summary>Todo's link made by hand on the consent page: not one the store made.</summary>
    private static Task ByHandAsync(StoreHost h) => h.Links.Centre.Data.ExecAsync("update app_links set by_store = false", CancellationToken.None);

    [Fact]
    public async Task A_consent_link_at_the_stack_address_gets_google_and_no_other_strong_right()
    {
        await using var h = await StartAsync();
        await ByHandAsync(h);
        await h.Links.UploadAsync(GooglePage.Address, h.Owner, ClientFile());
        Assert.Contains("name=\"app\" value=\"todo\"", await PageAsync(h));

        Assert.NotEqual(HttpStatusCode.SeeOther, (await h.PostAsync("/store/todo/grant")).Status);          // the tap of the store: the agents and every strong right stay store-only
        Assert.DoesNotContain("agent", await ScopesAsync(h, Todo));
        Assert.DoesNotContain("google", await ScopesAsync(h, Todo));

        Assert.Equal(HttpStatusCode.SeeOther, (await h.PostAsync(GooglePage.Address, ("do", "grant"), ("app", "todo"))).Status);
        Assert.Contains("google", await ScopesAsync(h, Todo));
        Assert.DoesNotContain("agent", await ScopesAsync(h, Todo));
    }

    [Theory]
    [InlineData("elsewhere")]
    [InlineData("no_address")]
    [InlineData("two_links")]
    [InlineData("revoked")]
    public async Task A_consent_link_gets_nothing(string why)
    {
        await using var h = await StartAsync();
        await ByHandAsync(h);
        await h.Links.UploadAsync(GooglePage.Address, h.Owner, ClientFile());
        if (why == "elsewhere") h.Docker.Addresses["todo"] = "https://elsewhere.example.com";
        if (why == "no_address") h.Docker.Addresses.Remove("todo", out _);
        if (why == "two_links") await h.Links.Centre.Data.ExecAsync("with second as (insert into connected_apps (id, name, origin, return_uri, scopes, key_hash, linked_at) values (gen_random_uuid(), 'Todo', 'https://todo-2.example.com', 'https://todo-2.example.com/connect/back', '{}', 'throwaway-second', now()) returning id) insert into app_links (connected_app_id, origin, app_id) select id, 'https://todo-2.example.com', 'todo' from second", CancellationToken.None);
        if (why == "revoked") await h.Links.Centre.Data.ExecAsync("update connected_apps set revoked_at = now() where origin = $1", CancellationToken.None, Todo);

        Assert.DoesNotContain("name=\"app\" value=\"todo\"", await PageAsync(h));
        Assert.NotEqual(HttpStatusCode.SeeOther, (await h.PostAsync(GooglePage.Address, ("do", "grant"), ("app", "todo"))).Status);
        Assert.DoesNotContain("google", await ScopesAsync(h, Todo));
        Assert.Equal(0, await h.Links.CountAsync("select count(*) from account_audit where event = 'store.grant'"));
    }

    [Fact]
    public async Task The_store_names_the_one_missing_right_on_the_card_the_row_and_the_page_of_the_app()
    {
        await using var h = await StartAsync();
        foreach (var path in new[] { "/store", "/store/installed", "/store/notes/install" })
        {
            var html = (await h.GetAsync(path)).Html;
            Assert.True(html.Contains("Allow Google", StringComparison.Ordinal) && html.Contains("action=\"/store/notes/grant\"", StringComparison.Ordinal), path);
        }
        Assert.Contains("Google missing", (await h.GetAsync("/store/installed")).Html);          // the words stand beside the round key of a phone
    }
}

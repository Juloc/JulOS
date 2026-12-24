using System.Net;
using System.Text.RegularExpressions;
using JulOS.Store;

namespace JulOS.Tests.Store;

/// <summary>
/// The store's list and the page of one app (decision 149): the departments (the family, a source's own apps, all the rest), the search, the categories and the view together by links, what is missing is left out, words of the docker app are only ever text, and only the owner gets in.
/// Every app, source and address here is made up (SEC-06).
/// </summary>
public class StoreShelvesTests
{
    private const string Source = "Acme", SourceUrl = "https://github.com/acme/store";

    private static Dictionary<string, object?> Foreign(string category, string homepage) => new()
    {
        ["foreign"] = true, ["source"] = Source, ["sourceUrl"] = SourceUrl, ["category"] = category, ["homepage"] = homepage,
    };

    /// <summary>Two family apps, one app of the source's own owner and one of another maker from the same source.</summary>
    private static async Task<StoreHost> HostAsync()
    {
        var h = await StoreHost.StartAsync();
        h.Docker.Catalog.Add(("painter", "Painter", "1.0.0", false, "home", 0, null));
        h.Docker.Catalog.Add(("wiki", "Wiki", "1.0.0", false, "home", 0, null));
        h.Docker.Extras["painter"] = Foreign("Media", "https://github.com/acme/painter");
        h.Docker.Extras["wiki"] = Foreign("Tools", "https://wiki.example.org");
        h.Docker.Extras["todo"] = new() { ["summary"] = new { en = "Tasks at a glance" }, ["category"] = "Tools" };
        return h;
    }

    private static int At(string html, string text) => html.IndexOf(text, StringComparison.Ordinal);

    private static bool Listed(string html, string app) => html.Contains("class=\"as-name\" href=\"/store/" + app + "/install\"", StringComparison.Ordinal);

    [Theory]
    [InlineData("https://github.com/acme/painter", "https://github.com/acme/store", true)]
    [InlineData("https://acme.github.io/painter", "https://github.com/Acme/store.git", true)]
    [InlineData("https://raw.githubusercontent.com/acme/painter/main/x", "https://github.com/acme/store", true)]
    [InlineData("https://github.com/other/painter", "https://github.com/acme/store", false)]
    [InlineData("https://www.example.com/painter", "https://example.com/store", true)]
    [InlineData("https://painter.example.org", "https://example.com/store", false)]
    [InlineData("https://github.com/", "https://github.com/", false)]
    [InlineData(null, "https://github.com/acme/store", false)]
    [InlineData("https://github.com/acme/painter", null, false)]
    public void The_same_owner_is_the_host_or_on_a_code_host_the_account(string? homepage, string? source, bool same) => Assert.Equal(same, StoreShelves.SameOwner(homepage, source));

    [Theory]
    [InlineData("1.2.0", "1.1.9", true)]
    [InlineData("1.2.0", "1.2.0", false)]
    [InlineData("1.1.0", "1.2.0", false)]
    [InlineData("1.2.0", "latest", false)]
    [InlineData(null, "1.2.0", false)]
    public void An_update_is_a_higher_version_of_the_store_never_a_guess(string? store, string running, bool ready)
    {
        Assert.Equal(ready, StoreShelves.UpdateReady(true, false, null, running, store));
        Assert.False(StoreShelves.UpdateReady(true, true, null, running, store));          // a system app is never rolled out by the store
    }

    [Fact]
    public async Task The_departments_are_the_family_then_the_source_s_own_apps_by_its_name_then_all_the_rest()
    {
        await using var h = await HostAsync();
        var html = (await h.GetAsync("/store")).Html;
        var (own, source, world) = (At(html, "JulOS apps"), At(html, "Acme store"), At(html, "From all over the world"));
        Assert.True(own >= 0 && source > own && world > source, "the three departments in order");
        Assert.InRange(At(html, "href=\"/store/painter/install\""), source, world);          // the owner of the source made it
        Assert.True(At(html, "href=\"/store/wiki/install\"") > world);                       // another maker's app from the same source
        Assert.InRange(At(html, "href=\"/store/todo/install\""), own, source);

        h.Docker.Extras["painter"].Remove("sourceUrl");          // without the source's address nothing is guessed
        html = (await h.GetAsync("/store")).Html;
        Assert.DoesNotContain("Acme store", html);
        Assert.True(At(html, "href=\"/store/painter/install\"") > At(html, "From all over the world"));
    }

    [Fact]
    public async Task Search_categories_and_view_work_together_by_links_and_without_script()
    {
        await using var h = await HostAsync();
        var all = (await h.GetAsync("/store")).Html;
        Assert.Contains("as-well large", all);
        Assert.Matches(new Regex("<form[^>]*action=\"/store\"[^>]*method=\"get\"|<form[^>]*method=\"get\"[^>]*action=\"/store\""), all);

        var tools = (await h.GetAsync("/store?cat=Tools")).Html;
        Assert.True(Listed(tools, "todo") && Listed(tools, "wiki"));
        Assert.False(Listed(tools, "painter") || Listed(tools, "notes"));

        var two = (await h.GetAsync("/store?cat=Tools&cat=Media")).Html;
        Assert.True(Listed(two, "todo") && Listed(two, "wiki") && Listed(two, "painter"));

        var both = (await h.GetAsync("/store?cat=Tools&cat=Media&q=glance&view=small")).Html;
        Assert.True(Listed(both, "todo"));
        Assert.False(Listed(both, "wiki") || Listed(both, "painter"));
        Assert.DoesNotContain("as-well large", both);
        Assert.Contains("cat=tools&amp;cat=media", both);          // the switch of the view keeps the search and the categories
        Assert.Matches(new Regex("href=\"/store\\?cat=tools&amp;cat=media&amp;view=large&amp;q=glance\""), both);

        var none = (await h.GetAsync("/store?q=zzz-nothing")).Html;
        Assert.Contains("No app matches.", none);
        Assert.Equal(HttpStatusCode.OK, (await h.GetAsync("/store?view=%3Cscript%3E&cat=%00&q=" + new string('x', 500))).Status);
    }

    [Fact]
    public async Task A_new_or_just_updated_app_stands_in_the_hero_with_its_mark_and_without_such_days_there_is_no_hero()
    {
        await using var h = await HostAsync();
        Assert.DoesNotContain("hero-carousel", (await h.GetAsync("/store")).Html);
        var today = h.Links.Centre.Clock.GetUtcNow().UtcDateTime;
        string Day(int back) => today.AddDays(-back).ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture);
        h.Docker.Extras["todo"]["addedAt"] = Day(1);
        h.Docker.Extras["wiki"]["updatedAt"] = Day(2);
        h.Docker.Extras["painter"]["addedAt"] = Day(90);
        var html = (await h.GetAsync("/store")).Html;
        Assert.Contains("hero-carousel", html);
        Assert.Contains("New in the store", html);
        Assert.Contains("Just updated", html);
        Assert.Equal(2, Regex.Matches(html, "id=\"store-hero-\\d\"").Count);
        Assert.DoesNotContain("hero-carousel", (await h.GetAsync("/store?q=todo")).Html);          // with a search the answer stands first
    }

    [Fact]
    public async Task An_installed_app_with_an_older_running_version_has_the_one_key_Update_which_rolls_out_the_next_version()
    {
        await using var h = await HostAsync();
        h.Docker.Installed.Add("painter");
        h.Docker.Extras["painter"]["runningVersion"] = "0.9.0";
        var html = (await h.GetAsync("/store")).Html;
        Assert.Contains("action=\"/store/painter/reinstall\"", html);
        Assert.DoesNotContain("action=\"/store/painter/uninstall\"", html);
        var page = (await h.GetAsync("/store/painter/install")).Html;
        Assert.Contains("Update ready", page);
        Assert.Contains("0.9.0", page);
        var (answer, purpose) = await h.PressAsync("/store/painter/reinstall");
        Assert.Equal(Reinstall.Purpose, purpose);
        Assert.Equal(HttpStatusCode.SeeOther, answer.Status);
        Assert.True(h.Docker.Requests.Last(r => r.Path.EndsWith("/installs", StringComparison.Ordinal)).Body.GetProperty("replace").GetBoolean());
    }

    [Fact]
    public async Task The_page_of_an_app_shows_what_the_docker_app_says_and_leaves_out_what_it_does_not()
    {
        await using var h = await HostAsync();
        var bare = (await h.GetAsync("/store/todo/install")).Html;
        foreach (var part in new[] { "About this app", "What&#x27;s new", "as-pictures", "Running version", "Updated", "In the store since", ">Source<", "Homepage", "screenshot" })
            Assert.DoesNotContain(part, bare);
        Assert.Contains("has-mark", bare);          // no wide picture: the app's own picture stands whole, not blown up
        Assert.Contains("Good to know", bare);
        Assert.Contains("href=\"/store\"", bare);          // the way back

        h.Docker.Extras["todo"] = new()
        {
            ["description"] = new { en = "Keeps lists.\nShares them.", de = "Führt Listen." },
            ["features"] = new object[] { "Due dates", new { en = "Repeats", de = "Wiederholt" }, 5, "" },
            ["releaseNotes"] = "- Faster search\n- A new list view",
            ["addedAt"] = "2026-01-05", ["updatedAt"] = "not a day",
            ["screenshots"] = new object[] { new Dictionary<string, object?> { ["url"] = "/api/install/v1/apps/todo/screenshots/0" }, new Dictionary<string, object?> { ["url"] = "/api/install/v1/apps/todo/screenshots/1" } },          // one picture alone stands in the banner only
        };
        var full = (await h.GetAsync("/store/todo/install")).Html;
        foreach (var part in new[] { "About this app", "Keeps lists.", "Shares them.", "Due dates", "Repeats", "Faster search", "A new list view", "id=\"notes\"", "href=\"#notes\"", "has-shot", "as-pictures", "Todo, picture 1", "In the store since", "2026-01-05" })
            Assert.Contains(part, full);
        Assert.DoesNotContain("has-mark", full);
        Assert.DoesNotContain("Updated", full);
        Assert.Contains("id=\"install-form\"", full);          // and it still installs
    }

    [Fact]
    public async Task Words_of_the_docker_app_are_text_and_never_markup_and_over_long_ones_are_cut()
    {
        await using var h = await HostAsync();
        const string evil = "<script>alert(1)</script>";
        h.Docker.Extras["wiki"] = new()
        {
            ["foreign"] = true, ["source"] = "<b>Src</b>", ["sourceUrl"] = "https://github.com/acme/store", ["homepage"] = "https://github.com/acme/wiki",
            ["category"] = "<i>cat</i>", ["summary"] = new { en = evil }, ["description"] = evil + new string('d', 3000), ["features"] = new[] { evil },
            ["releaseNotes"] = evil, ["runningVersion"] = "<u>9</u>",
        };
        foreach (var path in new[] { "/store", "/store/wiki/install" })
        {
            var html = (await h.GetAsync(path)).Html;
            Assert.DoesNotContain(evil, html);
            Assert.DoesNotContain("<b>Src", html);
            Assert.DoesNotContain("<i>cat", html);
            Assert.DoesNotContain("<u>9", html);
            Assert.DoesNotContain(new string('d', StoreRules.MaxDescription), html);
        }
        Assert.Contains("&lt;b&gt;Src&lt;/b&gt; store", (await h.GetAsync("/store")).Html);
    }

    [Fact]
    public async Task The_list_and_the_page_of_an_app_are_the_owners_alone_with_any_address()
    {
        await using var h = await HostAsync();
        foreach (var path in new[] { "/store?q=todo&cat=Tools&view=small", "/store/wiki/install" })
        {
            Assert.Equal(HttpStatusCode.Forbidden, (await h.GetAsync(path, h.Member)).Status);
            Assert.NotEqual(HttpStatusCode.OK, (await h.Links.GetAsync(path, null)).Status);
        }
    }

    // ---- who reaches a new app (decision 150) ----

    private static (string Reach, bool Protected) Sent(StoreHost h)
    {
        var body = h.Docker.Requests.Last(r => r.Method == HttpMethod.Post && r.Path.EndsWith("/installs", StringComparison.Ordinal)).Body;
        return (body.GetProperty("reach").GetString()!, body.GetProperty("protected").GetBoolean());
    }

    [Theory]
    [InlineData(null, "internet", true)]
    [InlineData("protected", "internet", true)]
    [InlineData("home", "home", false)]
    [InlineData("open", "internet", false)]
    public async Task An_install_reaches_as_answered_and_with_no_answer_everywhere_only_behind_the_sign_in(string? access, string reach, bool isProtected)
    {
        await using var h = await StoreHost.StartAsync();
        (string, string)[] fields = access is null ? [("quick", "1")] : [("quick", "1"), ("access", access)];
        StoreHost.JobIdOf(await h.PostAsync("/store/todo/install", fields));
        Assert.Equal((reach, isProtected), Sent(h));
    }

    [Fact]
    public async Task The_owner_s_default_of_at_home_is_taken_and_a_default_of_open_is_refused()
    {
        await using var h = await StoreHost.StartAsync();
        var refused = await h.PostAsync("/store/admin", ("part", "access"), ("default_access", "open"));
        Assert.Equal(HttpStatusCode.UnprocessableEntity, refused.Status);
        Assert.Equal(HttpStatusCode.SeeOther, (await h.PostAsync("/store/admin", ("part", "access"), ("default_access", "home"))).Status);
        Assert.Contains("docker.example.com", (await h.GetAsync("/store/admin")).Html);          // the connection stays as it was
        StoreHost.JobIdOf(await h.PostAsync("/store/todo/install", ("quick", "1")));
        Assert.Equal(("home", false), Sent(h));
    }

    [Fact]
    public async Task The_install_asks_one_question_with_the_safe_answer_chosen()
    {
        await using var h = await StoreHost.StartAsync();
        var page = (await h.GetAsync("/store/todo/install")).Html;
        Assert.Matches(new Regex("name=\"access\" value=\"protected\" checked"), page);
        Assert.Contains("Open on the internet", page);
        Assert.DoesNotContain("name=\"reach\"", page);
        Assert.DoesNotContain("name=\"protected\"", page);
    }

    [Fact]
    public async Task An_open_install_and_every_other_is_refused_for_anyone_but_the_owner()
    {
        await using var h = await StoreHost.StartAsync();
        var member = await h.Links.PostAsync("/store/todo/install", h.Member, JulOS.Tests.Import.OldInstall.MemberId, ("quick", "1"), ("access", "open"));
        Assert.Equal(HttpStatusCode.Forbidden, member.Status);
        Assert.DoesNotContain(h.Docker.Requests, r => r.Method == HttpMethod.Post);
    }

    [Fact]
    public async Task A_member_gets_nothing_of_installed_and_of_the_administration()
    {
        await using var h = await HostAsync();
        foreach (var path in new[] { "/store/installed", "/store/installed/part", "/store/admin", "/store/settings", "/store/installs/" + Guid.NewGuid() + "/timeline" })
            Assert.Equal(HttpStatusCode.Forbidden, (await h.GetAsync(path, h.Member)).Status);
        Assert.Equal(HttpStatusCode.Forbidden, (await h.Links.PostAsync("/store/installed", h.Member, JulOS.Tests.Import.OldInstall.MemberId)).Status);
        Assert.Equal(HttpStatusCode.Forbidden, (await h.Links.PostAsync("/store/admin", h.Member, JulOS.Tests.Import.OldInstall.MemberId, ("docker_origin", "https://evil.example.com"))).Status);
        Assert.DoesNotContain(h.Docker.Requests, r => r.Method == HttpMethod.Post);
    }

    [Fact]
    public async Task The_old_addresses_lead_to_the_new_places()
    {
        await using var h = await StoreHost.StartAsync();
        var settings = await h.Links.GetAsync("/store/settings", h.Owner);
        Assert.Equal((HttpStatusCode.SeeOther, "/store/admin"), (settings.Status, settings.Location));
        var id = StoreHost.JobIdOf(await h.PostAsync("/store/todo/install", ("quick", "1")));
        var progress = await h.Links.GetAsync("/store/installs/" + id, h.Owner);
        Assert.Equal((HttpStatusCode.SeeOther, "/store/todo/install?job=" + id.ToString("D")), (progress.Status, progress.Location));
    }

    // ---- the installed apps (decision 150) ----

    [Fact]
    public async Task The_installed_apps_stand_in_one_list_updates_first_and_update_all_rolls_them_out_one_after_another()
    {
        await using var h = await HostAsync();
        h.Docker.Installed.UnionWith(["todo", "painter", "notes"]);
        h.Docker.Extras["todo"]["runningVersion"] = "1.0.0";
        h.Docker.Extras["notes"] = new() { ["runningVersion"] = "0.1.0" };
        var list = (await h.GetAsync("/store/installed")).Html;
        Assert.DoesNotContain("data-id=\"wiki\"", list);          // not installed
        Assert.True(At(list, "data-id=\"painter\"") > At(list, "data-id=\"todo\""), "an app with an update stands before one without");
        Assert.Contains("Update all", list);
        Assert.Contains("/store/todo/uninstall", list);

        Assert.Matches("data-job=\"job-all\"", list);          // "Update all" is the key of the page's bar that counts itself
        Assert.Matches("<form[^>]*action=\"/store/installed\"", list);
        Assert.Contains("value=\"" + UpdateAll.Purpose + "\"", list);
        var answer = await h.PostAsync("/store/installed", ("_confirms", UpdateAll.Purpose));
        Assert.Equal(HttpStatusCode.SeeOther, answer.Status);
        int Starts() => h.Docker.Requests.Count(r => r.Method == HttpMethod.Post && r.Path.EndsWith("/installs", StringComparison.Ordinal));
        Assert.Equal(1, Starts());          // one job at a time
        Assert.Contains("Waiting for its turn", (await h.GetAsync("/store/installed")).Html);
        await h.PollAsync();
        Assert.Equal(1, Starts());
        h.Docker.Jobs.Values.Single().Outcome = "ok";
        await h.PollAsync();
        Assert.Equal(2, Starts());
        h.Docker.Jobs.Values.Last().Outcome = "ok";
        await h.PollAsync();
        await h.PollAsync();
        Assert.Equal(2, Starts());
        Assert.Equal(2, await h.Links.CountAsync("select count(*) from store_installs where kind = 'reinstall' and state = 'done'"));
    }
}

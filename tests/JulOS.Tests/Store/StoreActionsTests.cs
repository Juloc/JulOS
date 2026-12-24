using System.Net;
using System.Text.RegularExpressions;
using JulOS.Store;

namespace JulOS.Tests.Store;

/// <summary>
/// An installed app of the store has Open, Repair and Uninstall on its tile and on its page, one tap each (decision 142); a system app has no Repair and no Uninstall; a foreign app has Open and never Connect; Uninstall keeps the data (the docker app is sent no delete flag);
/// the page of an app has the app's name as its title. Against the stand-in of the docker app; every address is made up (SEC-06).
/// </summary>
public class StoreActionsTests
{
    private static async Task<StoreHost> InstalledAsync(bool foreign)
    {
        var h = await StoreHost.StartAsync();
        var app = foreign ? "wiki" : "todo";
        if (foreign)
        {
            h.Docker.Catalog.Add(("wiki", "Wiki", "2.0.0", false, "home", 0, null));
            h.Docker.Extras["wiki"] = new() { ["foreign"] = true };
        }
        StoreHost.JobIdOf(await h.PostAsync($"/store/{app}/install", ("host", app + ".example.com"), ("reach", "home")));
        if (!foreign) await h.Links.InstallAsync(h.SentCode());
        h.Docker.Jobs.Values.Single().Outcome = "ok";
        await h.PollAsync();
        h.Docker.Installed.Add(app);
        return h;
    }

    /// <summary>The part of the store's list that is the tile of one app: from its name's link to the next tile.</summary>
    private static string Tile(string html, string app)
    {
        var start = html.IndexOf("href=\"/store/" + app + "/install\"", StringComparison.Ordinal);
        Assert.True(start >= 0, "no tile for " + app);
        var end = html.IndexOf("/install\"", start + 40, StringComparison.Ordinal);
        return end < 0 ? html[start..] : html[start..end];
    }

    private static void HasThree(string html, string app, string openAt)
    {
        Assert.Contains($"href=\"/store/{app}/reinstall\"", html);          // the "⋮" of the banner leads to the short question
        Assert.Contains($"href=\"/store/{app}/uninstall\"", html);
        Assert.Contains("Repair", html);
        Assert.Contains("Uninstall", html);
        Assert.Contains($"href=\"{openAt}", html);
        Assert.Contains(">Open", html);
        Assert.DoesNotContain("Reinstall", html);
    }

    [Theory]
    [InlineData(false, "todo", "https://todo.example.com")]
    [InlineData(true, "wiki", "https://wiki.example.com")]
    public async Task An_installed_family_and_an_installed_foreign_app_have_one_key_Open_in_the_list_with_Repair_and_Uninstall_in_its_menu_and_on_the_page(bool foreign, string app, string origin)
    {
        await using var h = await InstalledAsync(foreign);
        var tile = Tile((await h.GetAsync("/store")).Html, app);
        Assert.Contains($"href=\"{origin}", tile);
        Assert.Contains("/reinstall", tile);          // Repair and Uninstall stand in the tile's "⋮"
        Assert.Contains("/uninstall", tile);
        HasThree((await h.GetAsync($"/store/{app}/install")).Html, app, origin);
        Assert.DoesNotContain("not found", (await h.GetAsync("/store")).Html);
    }

    [Fact]
    public async Task Repair_and_Uninstall_ask_their_short_question_whose_button_is_the_confirmation()
    {
        await using var h = await InstalledAsync(false);
        foreach (var (path, purpose) in new[] { ("/store/todo/reinstall", Reinstall.Purpose), ("/store/todo/uninstall", UninstallApp.Purpose) })
            Assert.Matches(new Regex("action=\"" + path + "\".{0,300}?_confirms[^>]*" + Regex.Escape(purpose), RegexOptions.Singleline), (await h.GetAsync(path)).Html);
    }

    [Fact]
    public async Task A_foreign_installed_app_has_no_Connect_on_its_tile_or_page()
    {
        await using var h = await InstalledAsync(true);
        Assert.DoesNotContain("/store/wiki/connect", Tile((await h.GetAsync("/store")).Html, "wiki"));
        Assert.DoesNotContain("/store/wiki/connect", (await h.GetAsync("/store/wiki/install")).Html);
    }

    [Fact]
    public async Task A_system_app_has_Open_but_no_Repair_and_no_Uninstall()
    {
        await using var h = await StoreHost.StartAsync();
        h.Docker.Catalog.Add(("caddy", "Caddy", "2.0.0", false, "home", 0, null));
        h.Docker.Installed.Add("caddy");
        h.Docker.SystemApps.Add("caddy");
        foreach (var html in new[] { Tile((await h.GetAsync("/store")).Html, "caddy"), (await h.GetAsync("/store/caddy/install")).Html })
        {
            Assert.DoesNotContain("/store/caddy/uninstall", html);
            Assert.DoesNotContain("/store/caddy/reinstall", html);
            Assert.DoesNotMatch(new Regex(">\\s*Repair\\s*<"), html);          // no button (the page's sentence may use the word)
        }
    }

    [Fact]
    public async Task Uninstall_keeps_the_data_the_docker_app_is_sent_the_app_and_no_delete_flag()
    {
        await using var h = await InstalledAsync(false);
        var (answer, purpose) = await h.PressAsync("/store/todo/uninstall");
        Assert.Equal(UninstallApp.Purpose, purpose);
        Assert.Equal(HttpStatusCode.SeeOther, answer.Status);
        var asked = h.Docker.Requests.Last(r => r.Path.EndsWith("/uninstalls", StringComparison.Ordinal));
        Assert.Equal("todo", asked.Body.GetProperty("app").GetString());
        Assert.Single(asked.Body.EnumerateObject());          // the app and nothing else: the contract has no flag for deleting data
    }

    [Fact]
    public async Task The_title_of_the_page_of_an_app_is_its_name_never_its_id()
    {
        await using var h = await InstalledAsync(false);
        h.Docker.Catalog.Add(("zz-9", "Zeta Nine", "1.0.0", false, "home", 0, null));
        foreach (var path in new[] { "/store/todo/install", "/store/zz-9/install" })
        {
            var html = (await h.GetAsync(path)).Html;
            var name = path.Contains("todo") ? "Todo" : "Zeta Nine";
            Assert.Matches(new Regex("<h1[^>]*>\\s*" + name + "\\s*</h1>"), html);
            Assert.DoesNotMatch(new Regex("<h1[^>]*>[^<]*(todo|zz-9)[^<]*</h1>"), html);
        }
    }
}

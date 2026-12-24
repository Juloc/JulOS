using System.Net;
using Base.Accounts;
using Base.Core;
using Base.Service;
using JulOS.Store;
using JulOS.Tests.Import;

namespace JulOS.Tests.Store;

/// <summary>The keys that show their job in themselves: the one part that answers them, the way back of a press, and "Open" of a finished one. The part and "Open" answer the owner alone; a post stays with the form token and the owner check.</summary>
public class StoreKeysTests
{
    private const string Keys = "/store/keys?at=cards";

    private static int Starts(StoreHost h) => h.Docker.Requests.Count(r => r.Method == HttpMethod.Post && r.Path.EndsWith("/installs", StringComparison.Ordinal));

    private static async Task<StoreHost> InstalledAsync()
    {
        var h = await StoreHost.StartAsync();
        AddCalendar(h);
        h.Docker.Installed.Add("todo");
        h.Docker.Addresses["todo"] = "https://todo.example.com";
        h.Docker.Extras["todo"] = new() { ["runningVersion"] = "1.0.0" };
        return h;
    }

    private static void AddCalendar(StoreHost h) => h.Docker.Catalog.Add(("calendar", "Calendar", "1.1.0", false, "home", 0, null));

    private static string Key(string html, string app)
    {
        var m = System.Text.RegularExpressions.Regex.Match(html, "<b-job-?key[^>]*id=\"job-" + app + "\".*?</b-job-?key>", System.Text.RegularExpressions.RegexOptions.Singleline);
        Assert.True(m.Success, "no key for " + app);
        return m.Value;
    }

    /// <summary>A press as the key's script sends it: the form's own fields and <c>Accept: text/html</c> alone.</summary>
    private static async Task<HttpResponseMessage> PressByScriptAsync(StoreHost h, string path, params (string, string)[] fields)
    {
        var page = (await h.GetAsync("/store")).Html;
        var token = System.Text.RegularExpressions.Regex.Match(page, "name=\"_token\"[^>]*value=\"([^\"]*)\"").Groups[1].Value;
        var request = new HttpRequestMessage(HttpMethod.Post, path) { Content = new FormUrlEncodedContent(fields.Append(("_token", token)).Select(f => new KeyValuePair<string, string>(f.Item1, f.Item2))) };
        request.Headers.Add("Cookie", Cookies.SessionName(new AppId(JulOSHost.AppIdValue), https: false) + "=" + h.Owner);
        request.Headers.Add("Origin", "http://localhost");
        request.Headers.Add("Accept", "text/html");
        var answer = await h.Links.Centre.Client.SendAsync(request);
        Assert.True(answer.StatusCode == HttpStatusCode.SeeOther, (int)answer.StatusCode + " " + token.Length + " " + await answer.Content.ReadAsStringAsync());
        return answer;
    }

    [Theory]
    [InlineData(Keys)]
    [InlineData("/store/keys?at=rows")]
    [InlineData("/store/keys?at=banner&app=todo")]
    [InlineData("/store/todo/open")]
    [InlineData("/store/installs/00000000-0000-0000-0000-000000000000/card")]
    public async Task Only_the_owner_gets_the_keys_and_the_way_to_an_app(string path)
    {
        await using var h = await InstalledAsync();

        var member = await h.GetAsync(path, h.Member);
        var nobody = await h.Links.GetAsync(path, null);

        foreach (var no in new[] { member, nobody })
        {
            Assert.NotEqual(HttpStatusCode.OK, no.Status);
            Assert.DoesNotContain("job-todo", no.Html);
            Assert.DoesNotContain("todo.example.com", no.Location ?? "");
        }
    }

    [Fact]
    public async Task A_post_without_the_form_token_or_by_another_person_starts_nothing()
    {
        await using var h = await InstalledAsync();

        await h.Links.PostAsync("/store/calendar/install", h.Member, OldInstall.MemberId, ("quick", "1"), ("back", "store"));
        using var request = new HttpRequestMessage(HttpMethod.Post, "/store/calendar/install") { Content = new FormUrlEncodedContent([new("quick", "1"), new("back", "store")]) };
        request.Headers.Add("Cookie", Cookies.SessionName(new AppId(JulOSHost.AppIdValue), https: false) + "=" + h.Owner);
        request.Headers.Add("Origin", "https://elsewhere.example.com");
        request.Headers.Add("Accept", "text/html");
        using var answer = await h.Links.Centre.Client.SendAsync(request);

        Assert.False(answer.IsSuccessStatusCode);
        Assert.Equal(0, Starts(h));
    }

    [Fact]
    public async Task A_press_leads_back_to_the_very_list_where_the_key_runs_and_the_part_says_the_same_until_the_job_is_done()
    {
        await using var h = await InstalledAsync();
        Assert.Contains("data-state=\"ready\"", Key((await h.GetAsync("/store?q=cal")).Html, "calendar"));

        using var press = await PressByScriptAsync(h, "/store/calendar/install", ("quick", "1"), ("back", "store"), ("q", "cal"), ("cat", "a b"), ("view", "small"));

        Assert.Equal("/store?q=cal&cat=a%20b&view=small", press.Headers.Location?.OriginalString);
        Assert.Equal(1, Starts(h));
        Assert.Contains("data-state=\"running\"", Key((await h.GetAsync("/store")).Html, "calendar"));          // a page opened in the middle of the job
        Assert.Contains("data-state=\"running\"", Key((await h.GetAsync(Keys)).Html, "calendar"));
        h.Docker.Jobs.Values.Single().Outcome = "ok";
        h.Docker.Installed.Add("calendar");
        h.Docker.Addresses["calendar"] = "https://calendar.example.com";
        await h.PollAsync();
        var done = Key((await h.GetAsync(Keys)).Html, "calendar");
        Assert.Contains("data-state=\"done\"", done);
        Assert.Contains("href=\"/store/calendar/open\"", done);
    }

    [Fact]
    public async Task A_way_back_is_never_an_address_of_the_request_and_without_the_script_the_answer_is_as_ever()
    {
        await using var h = await InstalledAsync();

        using var script = await PressByScriptAsync(h, "/store/calendar/install", ("quick", "1"), ("back", "https://elsewhere.example.com"));
        Assert.StartsWith("/store/installs/", script.Headers.Location?.OriginalString);

        var plain = await h.PostAsync("/store/todo/reinstall", ("back", "store"));
        Assert.StartsWith("/store/installs/", plain.Location);
    }

    [Fact]
    public async Task A_refused_press_is_said_on_the_key_and_locked_keys_stay_locked()
    {
        await using var h = await InstalledAsync();
        h.Docker.RenewKeeps = false;

        using var press = await PressByScriptAsync(h, "/store/todo/reinstall", ("back", "installed"), ("_confirms", Reinstall.Purpose));

        Assert.Equal("/store/installed", press.Headers.Location?.OriginalString);
        Assert.Equal(0, Starts(h));
        Assert.Contains("data-state=\"locked\"", Key((await h.GetAsync(Keys)).Html, "todo"));
        h.Docker.RenewKeeps = true;
        var said = Key((await h.GetAsync(Keys)).Html, "todo");
        Assert.Contains("data-state=\"failed\"", said);
        Assert.Contains("your settings are kept", said);
    }

    [Fact]
    public async Task Open_leads_to_the_address_JulOS_holds_and_an_app_without_one_to_its_page()
    {
        await using var h = await StoreHost.StartAsync();
        StoreHost.JobIdOf(await h.PostAsync("/store/todo/install", ("host", "todo.example.com"), ("reach", "home")));
        await h.Links.InstallAsync(h.SentCode());
        h.Docker.Jobs.Values.Single().Outcome = "ok";
        h.Docker.Installed.Add("todo");
        await h.PollAsync();

        var open = await h.GetAsync("/store/todo/open?to=https://elsewhere.example.com");
        Assert.Equal((HttpStatusCode.SeeOther, "https://todo.example.com/"), (open.Status, open.Location?.TrimEnd('/') + "/"));
        Assert.Equal("/store/calendar/install", (await h.GetAsync("/store/calendar/open")).Location);
    }

    [Fact]
    public async Task Update_all_counts_itself_and_the_page_has_a_key_for_each_writing_of_its_bar()
    {
        await using var h = await InstalledAsync();
        h.Docker.Installed.Add("calendar");
        h.Docker.Extras["calendar"] = new() { ["runningVersion"] = "0.0.1" };
        await h.PostAsync("/store/installed", ("_confirms", UpdateAll.Purpose));

        var part = (await h.GetAsync("/store/keys?at=rows")).Html;

        Assert.Contains("id=\"job-all-1\"", part);
        Assert.Contains("id=\"job-all-2\"", part);
        Assert.Contains("1 of 2", part);
        Assert.Contains("data-state=\"waiting\"", Key(part, "calendar") + Key(part, "todo"));
    }
}

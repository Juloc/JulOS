using System.Net;
using System.Text.RegularExpressions;
using Base.Data;
using Base.Service;
using JulOS.Store;

namespace JulOS.Tests.Store;

/// <summary>The sources on the administration of the store (decision 156): the key, the two dialogs, the rows and their menu, and that the token is in no page. Every address and token is made up (SEC-06).</summary>
public class StoreSourcePageTests
{
    private const string Token = "throwaway-source-token-0000000000000002";
    private const string Admin = "/store/admin", New = "/store/admin/sources/new";

    private static string RemovePath(FakeDockerApp.Source s) => $"/store/admin/sources/{s.Id:D}/remove";

    private static (string, string)[] Form(string name = "Acme", string url = "https://git.example.com/acme/store", string token = "") =>
        [("name", name), ("url", url), ("branch", ""), ("folder", ""), ("token", token)];

    private static FakeDockerApp.Source Seed(StoreHost h, string name = "Acme", string state = "ok", bool inUse = false)
    {
        var s = new FakeDockerApp.Source(name, "https://git.example.com/" + name.ToLowerInvariant() + "/store") { State = state, InUse = inUse };
        h.Docker.Sources.Add(s);
        return s;
    }

    [Fact]
    public async Task The_administration_has_the_key_in_its_bar_and_a_row_with_a_menu_for_every_source()
    {
        await using var h = await StoreHost.StartAsync();
        var acme = Seed(h);
        Seed(h, "Broken", state: "error");
        var page = (await h.GetAsync(Admin)).Html;
        Assert.Matches("<a[^>]*href=\"" + New + "\"[^>]*data-dialog", page);
        Assert.Contains("Add a source", page);
        Assert.Contains("https://git.example.com/acme/store", page);
        Assert.Contains("2 apps", page);
        Assert.Contains("Cannot be read", page);
        Assert.Matches("href=\"" + RemovePath(acme) + "\"[^>]*data-dialog", page);
        Assert.Contains("value=\"" + acme.Id.ToString("D") + "\"", page);          // "Load again" posts the source's id
        Assert.Contains("as-shelf as-one as-menus", page);          // a shelf in one column, every source with its "⋮"
        Assert.Contains("class=\"as-count\">2<", page);
        Assert.Contains("Load again", page);
    }

    [Fact]
    public async Task A_docker_app_without_the_door_has_no_key_and_the_dialogs_are_not_there()
    {
        await using var h = await StoreHost.StartAsync();
        h.Docker.SourceDoor = false;
        var page = (await h.GetAsync(Admin)).Html;
        Assert.DoesNotContain(New, page);
        Assert.DoesNotContain("Add a source", page);
        Assert.NotEqual(HttpStatusCode.OK, (await h.GetAsync(New)).Status);
    }

    [Theory]
    [InlineData("unknown_person", "does not know you yet. Sign in there once as an administrator.")]
    [InlineData("forbidden", "does not let you do this. Sign in there once as an administrator.")]
    public async Task A_refused_person_reads_what_to_do_and_sees_no_key(string code, string words)
    {
        await using var h = await StoreHost.StartAsync();
        h.Docker.RefusePerson = code;
        var page = WebUtility.HtmlDecode((await h.GetAsync(Admin)).Html);
        Assert.Contains(words, page);
        Assert.DoesNotContain(New, page);
    }

    [Fact]
    public async Task The_dialog_adds_a_source_and_the_list_shows_it()
    {
        await using var h = await StoreHost.StartAsync();
        var (answer, purpose) = await h.PressAsync(New, Form());
        Assert.Equal(AddStoreSource.Purpose, purpose);
        Assert.Equal((HttpStatusCode.SeeOther, Admin), (answer.Status, answer.Location));
        Assert.Contains("https://git.example.com/acme/store", (await h.GetAsync(Admin)).Html);
    }

    [Fact]
    public async Task The_token_is_in_no_page_not_after_a_refusal_and_not_after_a_post_without_the_press()
    {
        await using var h = await StoreHost.StartAsync();
        var dialog = (await h.GetAsync(New)).Html;
        Assert.Matches("<input[^>]*name=\"token\"[^>]*type=\"password\"", dialog);
        Assert.Contains("autocomplete=\"new-password\"", dialog);
        h.Docker.RefuseSource = ("source_exists", []);
        var (refused, _) = await h.PressAsync(New, Form(token: Token));
        Assert.Contains("There is already a source", refused.Html);
        Assert.DoesNotContain(Token, refused.Html);
        h.Docker.RefuseSource = ("invalid", ["folder"]);
        var (wrong, _) = await h.PressAsync(New, Form(token: Token));
        Assert.Contains("does not take this folder", wrong.Html);
        Assert.DoesNotContain(Token, wrong.Html);
        h.Docker.RefuseSource = null;
        h.Docker.SourceCalls.Clear();
        // without the confirm field "Really?" would write every field back: refused before the service
        var bare = await h.Links.PostAsync(New, h.Owner, null, Form(token: Token));
        Assert.DoesNotContain(Token, bare.Html);
        Assert.DoesNotContain(h.Docker.SourceCalls, c => c.Method == HttpMethod.Post);
        var (added, _) = await h.PressAsync(New, Form(token: Token));
        Assert.Equal(HttpStatusCode.SeeOther, added.Status);
        Assert.DoesNotContain(Token, (await h.GetAsync(Admin)).Html);
        Assert.DoesNotContain(Token, added.Location);
    }

    [Theory]
    [InlineData("https://someone:throwaway-in-address-0001@git.example.com/acme/store")]
    [InlineData("https://throwaway-in-address-0001@git.example.com/acme/store")]
    public async Task An_address_with_a_name_or_key_in_it_is_refused_and_the_key_is_neither_in_the_answer_nor_in_the_history(string url)
    {
        await using var h = await StoreHost.StartAsync();
        var (answer, _) = await h.PressAsync(New, Form(url: url));
        Assert.Contains("The key goes under", WebUtility.HtmlDecode(answer.Html));
        Assert.DoesNotContain("throwaway-in-address", answer.Html);
        var bare = await h.Links.PostAsync(New, h.Owner, null, Form(url: url));
        Assert.DoesNotContain("throwaway-in-address", bare.Html);
        Assert.DoesNotContain(h.Docker.SourceCalls, c => c.Method == HttpMethod.Post);
        Assert.Equal(0, await h.Links.Centre.Data.ScalarAsync<long>("select count(*) from account_audit where detail like '%throwaway-in-address%'", CancellationToken.None));
    }

    [Fact]
    public async Task The_history_line_of_a_source_holds_scheme_host_and_path_only()
    {
        await using var h = await StoreHost.StartAsync();
        var (answer, _) = await h.PressAsync(New, Form(url: "https://git.example.com:8443/acme/store?key=throwaway-query-0001#frag"));
        Assert.Equal(HttpStatusCode.SeeOther, answer.Status);
        Assert.Equal("Acme (https://git.example.com:8443/acme/store)", await h.Links.Centre.Data.ScalarAsync<string>("select detail from account_audit where event = 'store.source.add'", CancellationToken.None));
    }

    [Fact]
    public async Task A_post_without_the_form_token_does_nothing()
    {
        await using var h = await StoreHost.StartAsync();
        var source = Seed(h);
        foreach (var path in new[] { New, RemovePath(source), Admin })
        {
            using var request = new HttpRequestMessage(HttpMethod.Post, path)
            {
                Content = new FormUrlEncodedContent([new("part", "fetch"), new("source", source.Id.ToString("D")), new("name", "X"), new("url", "https://git.example.com/x"), new(StepUpRule.ButtonField, path == New ? AddStoreSource.Purpose : RemoveStoreSource.Purpose)]),
            };
            request.Headers.Add("Cookie", Cookies.SessionName(new AppId(JulOSHost.AppIdValue), https: false) + "=" + h.Owner);
            request.Headers.Add("Origin", "http://localhost");
            using var response = await h.Links.Centre.Client.SendAsync(request);
            Assert.False(response.IsSuccessStatusCode, path);
            Assert.NotEqual(HttpStatusCode.SeeOther, response.StatusCode);
        }
        Assert.DoesNotContain(h.Docker.SourceCalls, c => c.Method != HttpMethod.Get);
    }

    [Fact]
    public async Task Nobody_but_the_owner_gets_a_page_or_a_post()
    {
        await using var h = await StoreHost.StartAsync();
        var source = Seed(h);
        await h.GetAsync(Admin);          // the first visit pins the owner
        var other = await h.Links.Centre.Kit.AddPersonAsync("second-admin", "admin");
        h.Docker.SourceCalls.Clear();
        foreach (var session in new[] { h.Member, other.Token })
        {
            foreach (var path in new[] { Admin, New, RemovePath(source) })
                Assert.Equal((path, HttpStatusCode.Forbidden), (path, (await h.GetAsync(path, session)).Status));
            await h.Links.PostAsync(New, session, null, [.. Form(), (StepUpRule.ButtonField, AddStoreSource.Purpose)]);
            await h.Links.PostAsync(RemovePath(source), session, null, (StepUpRule.ButtonField, RemoveStoreSource.Purpose));
            await h.Links.PostAsync(Admin, session, null, ("part", "fetch"), ("source", source.Id.ToString("D")));
        }
        Assert.Empty(h.Docker.SourceCalls);
        Assert.Single(h.Docker.Sources);
    }

    [Fact]
    public async Task Load_again_reads_the_source_anew()
    {
        await using var h = await StoreHost.StartAsync();
        var source = Seed(h);
        var answer = await h.Links.PostAsync(Admin, h.Owner, null, ("part", "fetch"), ("source", source.Id.ToString("D")));
        Assert.Equal(Admin, answer.Location);
        Assert.Contains(h.Docker.SourceCalls, c => c.Method == HttpMethod.Post && c.Path == $"/sources/{source.Id:D}/fetch");
    }

    [Fact]
    public async Task A_source_with_apps_is_asked_twice_and_the_dialog_says_the_apps_stay()
    {
        await using var h = await StoreHost.StartAsync();
        var source = Seed(h, inUse: true);
        var (asked, purpose) = await h.PressAsync(RemovePath(source));
        Assert.Equal(RemoveStoreSource.Purpose, purpose);
        Assert.Equal(HttpStatusCode.OK, asked.Status);
        Assert.Contains("They stay, only the source goes.", asked.Html);
        Assert.Matches("name=\"confirm\"[^>]*value=\"1\"", asked.Html);
        Assert.Single(h.Docker.Sources);
        var (removed, _) = await h.PressAsync(RemovePath(source), ("confirm", "1"));
        Assert.Equal((HttpStatusCode.SeeOther, Admin), (removed.Status, removed.Location));
        Assert.Empty(h.Docker.Sources);
    }

    [Fact]
    public async Task A_source_without_apps_goes_at_the_first_press()
    {
        await using var h = await StoreHost.StartAsync();
        var (removed, _) = await h.PressAsync(RemovePath(Seed(h)));
        Assert.Equal(HttpStatusCode.SeeOther, removed.Status);
        Assert.Empty(h.Docker.Sources);
    }

    [Fact]
    public async Task Words_of_the_docker_app_are_text_and_never_markup()
    {
        await using var h = await StoreHost.StartAsync();
        h.Docker.Sources.Add(new FakeDockerApp.Source("<img src=x onerror=alert(1)>", "https://git.example.com/\"><script>x</script>"));
        var page = (await h.GetAsync(Admin)).Html;
        Assert.DoesNotContain("<img src=x", page);
        Assert.DoesNotContain("<script>x</script>", page);
        Assert.Contains("&lt;img src=x", page);
    }
}

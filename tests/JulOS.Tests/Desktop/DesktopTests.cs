using Base.Data;
using System.Net;
using System.Text.Json;
using Base.Ui;
using Base.Core;
using JulOS.Desktop;
using JulOS.Tests.Access;
using JulOS.Tests.Import;
using Microsoft.Extensions.DependencyInjection;

namespace JulOS.Tests.Desktop;

/// <summary>
/// The desktop at <c>/</c> (step 5, decision 62) on the imported made-up install with a second app: the grid is a list of links without script, a person sees the apps they have a role in (the owner every app that is on), the page lets a window frame exactly the origins JulOS
/// holds, a form of the desk is handed to <c>ChangeDesk</c> and "my apps" is a page of its own. Nobody here is real (SEC-06).
/// </summary>
public class DesktopTests
{
    private static async Task<AccessHost> StartAsync()
    {
        var a = await AccessHost.StartAsync();
        await a.Host.Kit.App.Services.GetRequiredService<DeskMemory>().LoadAsync(a.Host.Data, CancellationToken.None);          // what the worker does within 20 seconds
        return a;
    }

    [Fact]
    public async Task The_panel_over_the_clock_asks_for_the_keys_and_the_page_of_all_messages_opens_with_more_than_a_hundred()
    {
        await using var a = await StartAsync();
        await a.Host.Data.ExecAsync("insert into notifications (user_id, app, kind, key, title) select $1, 'julos', 'approval', 'made-up-' || n, 'Made-up message ' || n from generate_series(1, 101) n", CancellationToken.None, OldInstall.OwnerId);

        var desk = (await a.GetAsync("/", a.Owner)).Html;
        Assert.Matches("data-src=\"[^\"]*keys", desk);

        var first = await a.GetAsync("/notifications", a.Owner);
        Assert.Equal(HttpStatusCode.OK, first.Status);
        var older = System.Text.RegularExpressions.Regex.Match(first.Html, "href=\"(/notifications\\?[^\"]+)\"[^>]*>(?:(?!</a>).)*Older", System.Text.RegularExpressions.RegexOptions.Singleline);
        Assert.True(older.Success, "no key for the older messages");
        Assert.Equal(HttpStatusCode.OK, (await a.GetAsync(System.Net.WebUtility.HtmlDecode(older.Groups[1].Value), a.Owner)).Status);
    }

    [Fact]
    public async Task Without_script_the_desk_shows_the_apps_of_the_person_as_links_and_the_owner_sees_every_app_that_is_on()
    {
        await using var a = await StartAsync();
        var member = await a.GetAsync("/", a.Member);
        Assert.Equal(HttpStatusCode.OK, member.Status);
        Assert.Contains("href=\"https://app.example.com/\"", member.Html);
        Assert.DoesNotContain("https://second.example.com/", member.Html);
        Assert.DoesNotContain("Blocked App", member.Html);
        Assert.DoesNotContain("href=\"/centre\"", member.Html);                       // the centre and the store are the owner's tiles
        Assert.Contains("href=\"/approvals\"", member.Html);

        var owner = await a.GetAsync("/", a.Owner);
        Assert.Contains("href=\"https://app.example.com/\"", owner.Html);
        Assert.Contains("href=\"https://second.example.com/\"", owner.Html);
        Assert.Contains("href=\"/centre\"", owner.Html);
        Assert.DoesNotContain("Blocked App", owner.Html);
    }

    [Fact]
    public async Task Only_the_linked_Remote_app_may_use_the_microphone_in_its_window_and_only_for_a_person_who_has_it()
    {
        await using var a = await StartAsync();
        async Task<(string Policy, string Html)> DeskAsync(string session)
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, "/");
            request.Headers.Add("Cookie", Base.Service.Cookies.SessionName(new Base.Service.AppId(JulOSHost.AppIdValue), https: false) + "=" + session);
            using var response = await a.Host.Client.SendAsync(request);
            return (string.Join(" ", response.Headers.GetValues("Permissions-Policy")), await response.Content.ReadAsStringAsync());
        }
        var before = await DeskAsync(a.Owner);
        Assert.Contains("microphone=()", before.Policy);
        Assert.DoesNotContain("data-asks", before.Html);

        await a.Host.Data.ExecAsync("""
            with c as (insert into connected_apps (id, origin, name, return_uri, scopes, key_hash, linked_at) values (gen_random_uuid(), 'https://second.example.com', 'Remote', 'https://second.example.com/back', array['signin'], 'x', now()) returning id)
            insert into app_links (connected_app_id, oidc_app_id, app_id, origin) select c.id, o.id, 'remote', 'https://second.example.com' from c, oidc_apps o where o.redirect_uris[1] like 'https://second.example.com%'
            """, CancellationToken.None);
        await a.Host.Kit.App.Services.GetRequiredService<DeskMemory>().LoadAsync(a.Host.Data, CancellationToken.None);
        var owner = await DeskAsync(a.Owner);
        Assert.Contains("microphone=(self \"https://second.example.com\")", owner.Policy);
        Assert.Contains("camera=()", owner.Policy);
        Assert.Contains("data-asks", owner.Html);
        Assert.Contains("data-remote-app", owner.Html);
        var member = await DeskAsync(a.Member);          // has no role in it: no tile, no window, no word about it
        Assert.Contains("microphone=()", member.Policy);
        Assert.DoesNotContain("data-asks", member.Html);

        await a.Host.Data.ExecAsync("update connected_apps set revoked_at = now() where origin = 'https://second.example.com'", CancellationToken.None);
        await a.Host.Kit.App.Services.GetRequiredService<DeskMemory>().LoadAsync(a.Host.Data, CancellationToken.None);
        Assert.Contains("microphone=()", (await DeskAsync(a.Owner)).Policy);
    }

    [Fact]
    public async Task A_window_may_frame_the_origins_JulOS_holds_and_no_others()
    {
        await using var a = await StartAsync();
        using var request = new HttpRequestMessage(HttpMethod.Get, "/");
        request.Headers.Add("Cookie", Base.Service.Cookies.SessionName(new Base.Service.AppId(JulOSHost.AppIdValue), https: false) + "=" + a.Owner);
        using var response = await a.Host.Client.SendAsync(request);
        var csp = string.Join(" ", response.Headers.GetValues("Content-Security-Policy"));
        var frame = csp.Split(';').Select(p => p.Trim()).Single(p => p.StartsWith("frame-src", StringComparison.Ordinal));
        Assert.Contains("https://app.example.com", frame);
        Assert.Contains("https://second.example.com", frame);
        Assert.DoesNotContain("*", frame);
        Assert.DoesNotContain("evil", frame);
    }

    [Fact]
    public async Task The_desk_frames_itself_first_so_the_sign_in_of_an_app_in_a_window_reaches_the_authorize_door()
    {
        await using var a = await StartAsync();
        using var request = new HttpRequestMessage(HttpMethod.Get, "/");
        request.Headers.Add("Cookie", Base.Service.Cookies.SessionName(new Base.Service.AppId(JulOSHost.AppIdValue), https: false) + "=" + a.Owner);
        using var response = await a.Host.Client.SendAsync(request);
        var csp = string.Join(" ", response.Headers.GetValues("Content-Security-Policy"));
        var frame = csp.Split(';').Select(p => p.Trim()).Single(p => p.StartsWith("frame-src", StringComparison.Ordinal));
        Assert.StartsWith("frame-src 'self' https://", frame);                                        // decision 90: 'self', then the app origins
        Assert.Equal(1, frame.Split(' ').Count(t => t == "'self'"));
        Assert.DoesNotContain("*", frame);
    }

    [Fact]
    public async Task A_form_of_the_desk_is_handed_to_ChangeDesk_and_comes_back_to_the_desk()
    {
        await using var a = await StartAsync();
        var done = await a.PostAsync("/", a.Member, null, ("kind", "pin"), ("value", "julos.approvals"));
        Assert.Equal(HttpStatusCode.SeeOther, done.Status);
        Assert.Equal("/", done.Location);
        Assert.Equal(1, await a.Host.CountAsync("select count(*) from user_settings where user_id = $1 and key = 'desk.pinned'", OldInstall.MemberId));
        var wrong = await a.PostAsync("/", a.Member, null, ("kind", "nonsense"));
        Assert.NotEqual(HttpStatusCode.SeeOther, wrong.Status);
    }

    // ---- the windows of JulOS's own pages (SEC-02) ----

    private const string Device = "AAAAAAAAAAAAAAAAAAAAAA";

    /// <summary>Stores a layout of one device for the person (the settings key of the base's desk) and reads the desk with that device's cookie.</summary>
    private static async Task<string> DeskWithAsync(AccessHost a, Guid user, string session, string href, string app = "julos")
    {
        var layout = JsonSerializer.Serialize(new[] { new { device = Device, windows = new[] { new { app, href, x = 0.1, y = 0.1, w = 0.5, h = 0.5, state = "tr" } } } });
        await a.Host.Data.ExecAsync("insert into user_settings (user_id, key, value) values ($1, 'desk.windows', $2::jsonb) on conflict (user_id, key) do update set value = excluded.value", CancellationToken.None, user, layout);
        using var request = new HttpRequestMessage(HttpMethod.Get, "/");
        var id = new Base.Service.AppId(JulOSHost.AppIdValue);
        request.Headers.Add("Cookie", Base.Service.Cookies.SessionName(id, https: false) + "=" + session + "; " + Base.Service.DeviceMark.CookieName(id, https: false) + "=" + Device);
        request.Headers.Add("Accept-Language", "en");
        using var response = await a.Host.Client.SendAsync(request);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return await response.Content.ReadAsStringAsync();
    }

    private static int Windows(string html) => System.Text.RegularExpressions.Regex.Matches(html, "class=\"d-wbody\"><div><a ").Count;

    [Theory]
    [InlineData("/approvals")]
    [InlineData("/approvals/sub")]
    public async Task A_window_of_an_own_place_the_person_left_open_comes_back_in_the_desk(string href)
    {
        await using var a = await StartAsync();
        Assert.Equal(1, Windows(await DeskWithAsync(a, OldInstall.MemberId, a.Member, href)));
    }

    [Theory]
    [InlineData("https://remote.example.com/session/5", "https://remote.example.com/session/5")]
    [InlineData("https://remote.example.com:8443/session/5", "https://remote.example.com/")]
    [InlineData("http://remote.example.com/session/5", "https://remote.example.com/")]
    [InlineData("https://remote.example.com.evil.example/session/5", "https://remote.example.com/")]
    [InlineData("https://remote.example.com@evil.example/", "https://remote.example.com/")]
    [InlineData("https://a@remote.example.com/", "https://remote.example.com/")]
    [InlineData("//remote.example.com/session/5", "https://remote.example.com/")]
    [InlineData("javascript:alert(1)", "https://remote.example.com/")]
    [InlineData("", "https://remote.example.com/")]
    public void A_window_of_a_connected_app_comes_back_where_it_was_left_but_only_at_the_origin_JulOS_holds(string left, string shown) =>
        Assert.Equal(shown, JulOS.Desktop.DeskPlaces.Back("https://remote.example.com/", left));

    [Fact]
    public async Task The_owner_gets_the_window_of_the_store_back()
    {
        await using var a = await StartAsync();
        var html = await DeskWithAsync(a, OldInstall.OwnerId, a.Owner, "/store");
        Assert.Equal(1, Windows(html));
    }

    [Theory]
    [InlineData("//evil.example/x")]
    [InlineData("https://evil.example")]
    [InlineData("/nothing")]
    [InlineData("/approvalsx")]
    public async Task A_stored_window_of_JulOS_at_an_address_no_own_tile_holds_shows_nothing(string href)
    {
        await using var a = await StartAsync();
        var html = await DeskWithAsync(a, OldInstall.MemberId, a.Member, href);
        Assert.Equal(0, Windows(html));
        Assert.DoesNotContain("evil.example", html);
    }

    [Fact]
    public async Task A_person_who_is_not_the_owner_is_not_given_a_window_of_an_owner_only_place()
    {
        await using var a = await StartAsync();
        Assert.Equal(0, Windows(await DeskWithAsync(a, OldInstall.MemberId, a.Member, "/centre")));
    }

    [Fact]
    public void An_own_place_is_a_tile_path_or_one_below_it_on_a_path_boundary()
    {
        var tiles = new[] { new AppEntry("julos.store", "Store", "/icon.svg", "/store") };
        Assert.True(JulOS.Desktop.DeskPlaces.IsOwnPlace(tiles, "/store"));
        Assert.True(JulOS.Desktop.DeskPlaces.IsOwnPlace(tiles, "/store/settings"));
        Assert.True(JulOS.Desktop.DeskPlaces.IsOwnPlace(tiles, "/store?x=1"));
        Assert.False(JulOS.Desktop.DeskPlaces.IsOwnPlace(tiles, "/storex"));
        Assert.False(JulOS.Desktop.DeskPlaces.IsOwnPlace(tiles, "/centre"));
        Assert.False(JulOS.Desktop.DeskPlaces.IsOwnPlace(tiles, "//store"));
        Assert.False(JulOS.Desktop.DeskPlaces.IsOwnPlace(tiles, null));
    }

    // ---- the widgets of the linked apps (5c) ----

    private const string Widgets = """[{"id":"open","name":{"en":"Open tasks","de":"Offene Aufgaben"},"sizes":["1x1","2x1"],"path":"/widgets/open"},{"id":"evil","name":{"en":"Evil"},"sizes":["1x1"],"path":"/admin/secret"}]""";

    private static JsonElement Json(string text) => JsonDocument.Parse(text).RootElement.Clone();

    [Fact]
    public void Widget_entries_come_only_for_the_apps_of_the_person_whose_origin_a_window_may_frame_and_only_with_a_checked_path()
    {
        var about = new AboutMemory(TimeProvider.System);
        about.Set("https://todo.example.com", Json(Widgets));
        about.Set("https://other.example.com", Json(Widgets));
        var apps = new[] { new AppEntry("todo", "Todo", "/icon.svg", "https://todo.example.com/"), new AppEntry("other", "Other", "/icon.svg", "https://other.example.com/"), new AppEntry("julos.apps", "Apps", "/icon.svg", "/apps") };

        var entries = about.Entries(apps, ["https://todo.example.com"], "en");
        var one = Assert.Single(entries);                                      // other.example.com is not framed; the path "/admin/secret" is no widget path
        Assert.Equal("todo/open", one.Key);
        Assert.Equal("https://todo.example.com/widgets/open", one.Src);
        Assert.Equal("Open tasks", one.Name);
        Assert.Equal("Offene Aufgaben", Assert.Single(about.Entries(apps, ["https://todo.example.com"], "de")).Name);
        Assert.Empty(about.Entries([apps[1]], ["https://todo.example.com"], "en"));
    }

    [Fact]
    public void An_answer_that_is_an_hour_old_is_not_used()
    {
        var clock = new ManualTime(DateTimeOffset.UtcNow);
        var about = new AboutMemory(clock);
        about.Set("https://todo.example.com", Json(Widgets));
        var apps = new[] { new AppEntry("todo", "Todo", "/icon.svg", "https://todo.example.com/") };
        Assert.Single(about.Entries(apps, ["https://todo.example.com"], "en"));
        clock.Advance(AboutMemory.Stale + TimeSpan.FromSeconds(1));
        Assert.Empty(about.Entries(apps, ["https://todo.example.com"], "en"));
    }

    private sealed class Stub(Func<HttpRequestMessage, HttpResponseMessage> answer) : HttpMessageHandler
    {
        public List<Uri> Asked { get; } = [];
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct) { Asked.Add(request.RequestUri!); return Task.FromResult(answer(request)); }
    }

    private static AboutClient ClientOf(Stub stub) => new(new AboutHttp { Create = _ => new HttpClient(stub) }, null);

    [Fact]
    public async Task The_about_of_an_app_is_read_with_a_cap_and_a_redirect_a_fault_and_a_body_without_end_give_nothing()
    {
        var ok = new Stub(_ => new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("""{"id":"todo","widgets":[{"id":"open"}]}""") });
        Assert.Equal(1, (await ClientOf(ok).WidgetsAsync("https://todo.example.com", CancellationToken.None))!.Value.GetArrayLength());
        Assert.Equal(new Uri("https://todo.example.com/api/about"), Assert.Single(ok.Asked));

        var none = new Stub(_ => new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("""{"id":"files"}""") });
        Assert.Equal(0, (await ClientOf(none).WidgetsAsync("https://files.example.com", CancellationToken.None))!.Value.GetArrayLength());          // an app without widgets: an empty list, not a failure

        var redirect = new Stub(_ => new HttpResponseMessage(HttpStatusCode.Redirect) { Headers = { Location = new Uri("https://evil.example.com/") } });
        Assert.Null(await ClientOf(redirect).WidgetsAsync("https://todo.example.com", CancellationToken.None));
        Assert.Null(await ClientOf(new Stub(_ => new HttpResponseMessage(HttpStatusCode.InternalServerError))).WidgetsAsync("https://todo.example.com", CancellationToken.None));
        Assert.Null(await ClientOf(new Stub(_ => new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("{" + new string(' ', AboutClient.MaxBytes + 10) + "}") })).WidgetsAsync("https://todo.example.com", CancellationToken.None));
        Assert.Null(await ClientOf(new Stub(_ => new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("not json") })).WidgetsAsync("https://todo.example.com", CancellationToken.None));
    }

    [Fact]
    public async Task The_widget_picker_of_the_desk_offers_the_widgets_of_the_apps_the_person_has_a_tile_for_and_of_no_other()
    {
        await using var a = await StartAsync();
        var about = a.Host.Kit.App.Services.GetRequiredService<AboutMemory>();
        about.Set("https://app.example.com", Json(Widgets));
        about.Set("https://second.example.com", Json(Widgets));
        var member = await a.GetAsync("/?widgets=1", a.Member);
        Assert.Equal(HttpStatusCode.OK, member.Status);
        Assert.Contains("Open tasks", member.Html);
        Assert.Contains("name=\"value\" value=\"" + OldInstall.AppId + "\"", member.Html);                 // the picker's form names the app and the widget
        Assert.DoesNotContain(AccessHost.SecondId.ToString(), member.Html);
        Assert.DoesNotContain("/admin/secret", member.Html);
        var owner = await a.GetAsync("/?widgets=1", a.Owner);
        Assert.Contains("name=\"value\" value=\"" + AccessHost.SecondId + "\"", owner.Html);
    }
}

using System.Net;
using System.Text.RegularExpressions;
using Base.Service;
using JulOS.Store;

namespace JulOS.Tests.Store;

/// <summary>
/// What the docker app's entries bring to the store (the owner's yes of 19 December): the image route (<c>/store/media/...</c>) that fetches the docker app's door with JulOS's key and serves png, webp or jpeg from JulOS's own origin; the icon on the tile, the category, homepage and screenshots on the app's page; Open at the
/// start path; "Uninstall and delete data" with its one question; the Docker line only when the entry says so. Against the stand-in of the docker app; every address is made up (SEC-06).
/// </summary>
public class ForeignMediaTests
{
    private const string IconDoor = "/apps/todo/icon", IconUrl = "/api/install/v1/apps/todo/icon";

    private static async Task<StoreHost> HostWithIconAsync()
    {
        var h = await StoreHost.StartAsync();
        h.Docker.Extras["todo"] = new() { ["iconUrl"] = IconUrl };
        h.Docker.Images[IconDoor] = new(FakeDockerApp.Png(), "\"v1\"");
        return h;
    }

    private static async Task<HttpResponseMessage> RawAsync(StoreHost h, string path, string? session = null, string? ifNoneMatch = null)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, path);
        request.Headers.Add("Cookie", Cookies.SessionName(new AppId(JulOSHost.AppIdValue), https: false) + "=" + (session ?? h.Owner));
        request.Headers.Add("Accept-Language", "en");
        if (ifNoneMatch is not null) request.Headers.TryAddWithoutValidation("If-None-Match", ifNoneMatch);
        return await h.Links.Centre.Client.SendAsync(request);
    }

    // ---- the image route ----

    [Fact]
    public async Task The_icon_route_serves_a_png_from_JulOS_with_the_safe_headers_and_the_key_of_the_docker_app()
    {
        await using var h = await HostWithIconAsync();
        using var r = await RawAsync(h, "/store/media/todo/icon");
        Assert.Equal(HttpStatusCode.OK, r.StatusCode);
        Assert.Equal("image/png", r.Content.Headers.ContentType!.MediaType);
        Assert.Equal(FakeDockerApp.Png(), await r.Content.ReadAsByteArrayAsync());
        Assert.Equal("nosniff", r.Headers.GetValues("X-Content-Type-Options").Single());
        Assert.Equal("default-src 'none'; sandbox", r.Headers.GetValues("Content-Security-Policy").Single());
        Assert.True(r.Headers.CacheControl!.Private);
        Assert.False(r.Headers.CacheControl.NoStore);
        Assert.NotNull(r.Headers.ETag);
        Assert.Equal(FakeDockerApp.Key, h.Docker.ImageAsked.Single().Bearer);
    }

    [Fact]
    public async Task The_etag_is_passed_on_a_matching_request_is_a_304_and_the_docker_app_is_asked_with_its_own_etag()
    {
        await using var h = await HostWithIconAsync();
        using var first = await RawAsync(h, "/store/media/todo/icon");
        var etag = first.Headers.ETag!.ToString();
        using var again = await RawAsync(h, "/store/media/todo/icon", ifNoneMatch: etag);
        Assert.Equal(HttpStatusCode.NotModified, again.StatusCode);
        Assert.Empty(await again.Content.ReadAsByteArrayAsync());
        Assert.Equal("\"v1\"", h.Docker.ImageAsked.Last().IfNoneMatch);          // the docker app said 304 and the copy in memory stood
        using var other = await RawAsync(h, "/store/media/todo/icon", ifNoneMatch: "\"something-else\"");
        Assert.Equal(HttpStatusCode.OK, other.StatusCode);
    }

    [Fact]
    public async Task Webp_and_jpeg_pass_by_their_first_bytes_and_a_wrong_header_is_not_believed()
    {
        await using var h = await HostWithIconAsync();
        var webp = new byte[40]; "RIFF"u8.CopyTo(webp); "WEBP"u8.CopyTo(webp.AsSpan(8));
        var jpeg = new byte[40]; jpeg[0] = 0xFF; jpeg[1] = 0xD8; jpeg[2] = 0xFF;
        h.Docker.Images["/apps/todo/screenshots/0"] = new(webp, "\"w\"", Type: "text/html");
        h.Docker.Images["/apps/todo/screenshots/1"] = new(jpeg, "\"j\"", Type: "image/png");
        using var a = await RawAsync(h, "/store/media/todo/screenshots/0");
        using var b = await RawAsync(h, "/store/media/todo/screenshots/1");
        Assert.Equal("image/webp", a.Content.Headers.ContentType!.MediaType);
        Assert.Equal("image/jpeg", b.Content.Headers.ContentType!.MediaType);
    }

    [Fact]
    public async Task An_svg_a_body_over_256_KB_a_declared_length_over_it_and_a_missing_image_are_all_a_404()
    {
        await using var h = await HostWithIconAsync();
        h.Docker.Images["/apps/todo/screenshots/0"] = new(System.Text.Encoding.UTF8.GetBytes("<svg xmlns=\"http://www.w3.org/2000/svg\"><script>1</script></svg>"), "\"s\"", Type: "image/png");
        h.Docker.Images["/apps/todo/screenshots/1"] = new(FakeDockerApp.Png(256 * 1024 + 1), "\"big\"");
        h.Docker.Images["/apps/todo/screenshots/2"] = new(FakeDockerApp.Png(), "\"decl\"");
        using (var ok = await RawAsync(h, "/store/media/todo/screenshots/2")) Assert.Equal(HttpStatusCode.OK, ok.StatusCode);
        h.Docker.ImageDeclaredLength = 300_000;
        h.Docker.Images["/apps/todo/screenshots/3"] = new(FakeDockerApp.Png(), "\"decl2\"");
        foreach (var path in new[] { "/store/media/todo/screenshots/0", "/store/media/todo/screenshots/1", "/store/media/todo/screenshots/3", "/store/media/todo/screenshots/4", "/store/media/notes/icon" })
        {
            using var r = await RawAsync(h, path);
            Assert.Equal(HttpStatusCode.NotFound, r.StatusCode);
            Assert.NotEqual("image/png", r.Content.Headers.ContentType?.MediaType);
        }
    }

    [Fact]
    public async Task A_bad_app_id_a_bad_number_and_a_docker_app_that_does_not_answer_are_a_404_and_the_docker_app_is_not_asked_for_a_bad_one()
    {
        await using var h = await HostWithIconAsync();
        foreach (var path in new[] { "/store/media/Bad_Id/icon", "/store/media/-x/icon", "/store/media/todo/screenshots/6", "/store/media/todo/screenshots/01", "/store/media/todo/screenshots/a", "/store/media/todo/screenshots/-1" })
        {
            using var r = await RawAsync(h, path);
            Assert.Equal(HttpStatusCode.NotFound, r.StatusCode);
        }
        Assert.Empty(h.Docker.ImageAsked);
        h.Docker.Reachable = false;
        using var down = await RawAsync(h, "/store/media/todo/icon");
        Assert.Equal(HttpStatusCode.NotFound, down.StatusCode);
    }

    [Fact]
    public async Task Only_the_owner_gets_an_image()
    {
        await using var h = await HostWithIconAsync();
        using var member = await RawAsync(h, "/store/media/todo/icon", session: h.Member);
        Assert.NotEqual(HttpStatusCode.OK, member.StatusCode);
        Assert.Empty(h.Docker.ImageAsked);
    }

    [Fact]
    public void The_cache_is_bounded_in_count_and_in_bytes()
    {
        var cache = new StoreMediaCache();
        for (var i = 0; i < StoreMediaCache.MaxEntries + 10; i++) cache.Put("app" + i + "/icon", null, new MediaView(new byte[10], "image/png", "\"e\""));
        Assert.Equal(StoreMediaCache.MaxEntries, cache.Count);
        Assert.Null(cache.Get("app0/icon"));
        var big = new StoreMediaCache();
        for (var i = 0; i < 40; i++) big.Put("b" + i + "/icon", null, new MediaView(new byte[200 * 1024], "image/png", "\"e\""));
        Assert.True(big.Bytes <= StoreMediaCache.MaxBytes);
        Assert.NotNull(big.Get("b39/icon"));
    }

    // ---- the tile and the page ----

    [Fact]
    public async Task The_tile_shows_the_icon_from_JulOS_s_route_and_never_the_foreign_address_and_a_family_app_its_3d_picture()
    {
        await using var h = await HostWithIconAsync();
        h.Docker.Extras["notes"] = new() { ["iconUrl"] = "/api/install/v1/apps/notes/icon" };
        var html = (await h.GetAsync("/store")).Html;
        Assert.Contains("src=\"/store/media/notes/icon\"", html);
        Assert.Contains("/base/app-icons/to-do.svg", html);                                          // a family app: the base's picture, not the older icon of the app
        Assert.DoesNotContain("src=\"/store/media/todo/icon\"", html);
        Assert.DoesNotContain("/api/install/v1", html);
        h.Docker.Extras["notes"] = new() { ["iconUrl"] = "https://evil.example.com/x.png" };          // not the door's own address: no icon, the letter
        html = (await h.GetAsync("/store")).Html;
        Assert.DoesNotContain("src=\"/store/media/notes/icon\"", html);
        Assert.DoesNotContain("evil.example.com", html);
    }

    [Fact]
    public async Task The_page_shows_the_category_the_homepage_as_a_safe_link_and_the_screenshots_with_captions_as_text()
    {
        await using var h = await HostWithIconAsync();
        h.Docker.Extras["todo"]["category"] = "Lists";
        h.Docker.Extras["todo"]["homepage"] = "https://todo.example.com/about";
        h.Docker.Extras["todo"]["screenshots"] = new object[]
        {
            new Dictionary<string, object?> { ["url"] = "/api/install/v1/apps/todo/screenshots/0", ["caption"] = "A <b>list</b>" },
            new Dictionary<string, object?> { ["url"] = "/api/install/v1/apps/todo/screenshots/1" },
            new Dictionary<string, object?> { ["url"] = "https://evil.example.com/s.png", ["caption"] = "Foreign" },
            new Dictionary<string, object?> { ["url"] = "/api/install/v1/apps/other/screenshots/2" },
        };
        var html = (await h.GetAsync("/store/todo/install")).Html;
        Assert.Contains(">Lists<", html);
        Assert.Matches(new Regex("<a[^>]*href=\"https://todo.example.com/about\"[^>]*>"), html);
        Assert.Matches(new Regex("<a[^>]*href=\"https://todo.example.com/about\"[^>]*rel=\"noopener noreferrer\"|<a[^>]*rel=\"noopener noreferrer\"[^>]*href=\"https://todo.example.com/about\""), html);
        Assert.Contains("src=\"/store/media/todo/screenshots/0\"", html);
        Assert.Contains("src=\"/store/media/todo/screenshots/1\"", html);
        Assert.DoesNotContain("/screenshots/2", html);
        Assert.Contains("A &lt;b&gt;list&lt;/b&gt;", html);
        Assert.DoesNotContain("<b>list", html);
        Assert.DoesNotContain("evil.example.com", html);
        Assert.Contains("as-pictures", html);
    }

    [Fact]
    public async Task A_homepage_that_is_not_https_a_category_that_is_too_long_and_more_than_six_screenshots_are_left_out()
    {
        await using var h = await StoreHost.StartAsync();
        h.Docker.Extras["todo"] = new()
        {
            ["homepage"] = "http://todo.example.com/",
            ["category"] = new string('x', 41),
            ["screenshots"] = Enumerable.Range(0, 9).Select(i => new Dictionary<string, object?> { ["url"] = "/api/install/v1/apps/todo/screenshots/" + i }).ToArray(),
        };
        h.Docker.Extras["notes"] = new() { ["homepage"] = "javascript:alert(1)", ["category"] = "Notes" };
        var todo = (await h.GetAsync("/store/todo/install")).Html;
        Assert.DoesNotContain("http://todo.example.com/", todo);
        Assert.DoesNotContain(">Category<", todo);
        Assert.Equal(6, Regex.Matches(todo, "<a[^>]*href=\"/store/media/todo/screenshots/\\d\"").Count);
        var notes = (await h.GetAsync("/store/notes/install")).Html;
        Assert.DoesNotContain("javascript:", notes);
        Assert.Contains(">Category<", notes);
    }

    [Theory]
    [InlineData("/app/start", "https://wiki.example.com/app/start")]
    [InlineData("/", "https://wiki.example.com")]
    [InlineData("//evil.example.com", "https://wiki.example.com")]
    [InlineData("/a/../b", "https://wiki.example.com")]
    [InlineData("/a?x=1", "https://wiki.example.com")]
    [InlineData("start", "https://wiki.example.com")]
    public async Task Open_goes_to_the_address_plus_a_clean_start_path_and_to_the_address_alone_for_any_other(string path, string expected)
    {
        await using var h = await InstalledForeignAsync();
        h.Docker.Extras["wiki"]["path"] = path;
        foreach (var html in new[] { (await h.GetAsync("/store")).Html, (await h.GetAsync("/store/wiki/install")).Html })
        {
            Assert.Contains($"href=\"{expected}\"", html);
            Assert.DoesNotContain("evil.example.com", html);
        }
        // "Open" of a finished key leads to the same address, checked the same way
        Assert.Equal(expected.TrimEnd('/'), (await h.GetAsync("/store/wiki/open")).Location?.TrimEnd('/'));
    }

    // ---- uninstall and delete data ----

    [Fact]
    public async Task Uninstall_and_delete_data_is_a_button_of_the_apps_page_only_and_not_for_a_system_app()
    {
        await using var h = await InstalledForeignAsync();
        Assert.Contains("/store/wiki/uninstall-data", (await h.GetAsync("/store/wiki/install")).Html);
        Assert.DoesNotContain("uninstall-data", (await h.GetAsync("/store")).Html);
        h.Docker.Catalog.Add(("caddy", "Caddy", "2.0.0", false, "home", 0, null));
        h.Docker.Installed.Add("caddy");
        h.Docker.SystemApps.Add("caddy");
        Assert.DoesNotContain("uninstall-data", (await h.GetAsync("/store/caddy/install")).Html);
        Assert.NotEqual(HttpStatusCode.OK, (await h.GetAsync("/store/caddy/uninstall-data")).Status);
    }

    [Fact]
    public async Task The_question_says_the_data_goes_and_the_copy_is_kept_7_days_and_the_post_sends_deleteData_true_only_after_it()
    {
        await using var h = await InstalledForeignAsync();
        var question = (await h.GetAsync("/store/wiki/uninstall-data")).Html;
        Assert.Contains("data is deleted", question);
        Assert.Contains("7 days", question);
        Assert.DoesNotContain(h.Docker.Requests, r => r.Path.EndsWith("/uninstalls", StringComparison.Ordinal));          // reading the page and its question starts nothing
        var (answer, purpose) = await h.PressAsync("/store/wiki/uninstall-data");
        Assert.Equal(UninstallAppAndData.Purpose, purpose);
        Assert.Equal(HttpStatusCode.SeeOther, answer.Status);
        var asked = h.Docker.Requests.Single(r => r.Path.EndsWith("/uninstalls", StringComparison.Ordinal));
        Assert.Equal("wiki", asked.Body.GetProperty("app").GetString());
        Assert.True(asked.Body.GetProperty("deleteData").GetBoolean());
    }

    [Fact]
    public async Task The_plain_uninstall_sends_no_deleteData()
    {
        await using var h = await InstalledForeignAsync();
        var (answer, _) = await h.PressAsync("/store/wiki/uninstall");
        Assert.Equal(HttpStatusCode.SeeOther, answer.Status);
        var asked = h.Docker.Requests.Single(r => r.Path.EndsWith("/uninstalls", StringComparison.Ordinal));
        Assert.False(asked.Body.TryGetProperty("deleteData", out _));
    }

    // ---- the Docker line ----

    [Theory]
    [InlineData(true, true, true)]
    [InlineData(true, false, false)]
    [InlineData(false, true, true)]
    [InlineData(false, false, false)]
    public async Task The_page_says_the_app_gets_access_to_Docker_only_when_the_entry_says_it_mounts_the_socket(bool foreign, bool dockerAccess, bool shown)
    {
        await using var h = await StoreHost.StartAsync();
        h.Docker.Extras["todo"] = new() { ["foreign"] = foreign };
        if (dockerAccess) h.Docker.Extras["todo"]["dockerAccess"] = true;
        else if (!foreign) h.Docker.Extras["todo"]["dockerAccess"] = "yes";          // only the JSON true counts
        var html = (await h.GetAsync("/store/todo/install")).Html;
        Assert.Equal(shown, html.Contains("gets access to Docker", StringComparison.Ordinal));
    }

    [Fact]
    public async Task The_texts_are_german_too()
    {
        await using var h = await StoreHost.StartAsync();
        h.Docker.Extras["todo"] = new() { ["dockerAccess"] = true };
        using var request = new HttpRequestMessage(HttpMethod.Get, "/store/todo/install");
        request.Headers.Add("Cookie", Cookies.SessionName(new AppId(JulOSHost.AppIdValue), https: false) + "=" + h.Owner);
        request.Headers.Add("Accept-Language", "de");
        using var r = await h.Links.Centre.Client.SendAsync(request);
        Assert.Contains("bekommt Zugriff auf Docker", await r.Content.ReadAsStringAsync());
    }

    private static async Task<StoreHost> InstalledForeignAsync()
    {
        var h = await StoreHost.StartAsync();
        h.Docker.Catalog.Add(("wiki", "Wiki", "2.0.0", false, "home", 0, null));
        h.Docker.Extras["wiki"] = new() { ["foreign"] = true };
        StoreHost.JobIdOf(await h.PostAsync("/store/wiki/install", ("host", "wiki.example.com"), ("reach", "home")));
        h.Docker.Jobs.Values.Single().Outcome = "ok";
        await h.PollAsync();
        h.Docker.Installed.Add("wiki");
        return h;
    }
}

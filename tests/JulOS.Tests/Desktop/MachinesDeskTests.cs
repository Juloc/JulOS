using System.Net;
using Base.Data;
using Base.Ui;
using JulOS.Desktop;
using JulOS.Tests.Access;
using JulOS.Updates;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace JulOS.Tests.Desktop;

/// <summary>One machines tile, plain names and one update notice for each thing: the pure rules, and what a person really gets from the database. Nobody here is real (SEC-06).</summary>
public class MachinesDeskTests
{
    private static readonly Guid Person = Guid.NewGuid(), Stranger = Guid.NewGuid(), App = Guid.NewGuid(), Other = Guid.NewGuid();
    private static readonly HashSet<string> NoPictures = [];

    private static DeskSnapshot Snap(params DeskApp[] apps) =>
        new([], apps, new Dictionary<Guid, IReadOnlySet<Guid>> { [Person] = new HashSet<Guid> { App, Other } }, null);

    private static DeskApp Machines(string? linkId = "rechner") => new(App, "An app", "https://m.example.com/", linkId, linkId);

    [Fact]
    public void Whoever_has_the_machines_app_gets_it_in_the_place_of_the_built_in_tile()
    {
        var tiles = DeskTiles.For(Snap(Machines()), Person, "de", NoPictures);
        var tile = Assert.Single(tiles, t => t.Id == DeskTiles.MachinesPlace);
        Assert.Equal(("Rechner", "https://m.example.com/", "/base/app-icons/hosts.svg"), (tile.Name, tile.Href, tile.ImageHref));
        Assert.DoesNotContain(tiles, t => t.Id == App.ToString("D") || t.Href == "/hosts");
    }

    [Fact]
    public void A_tile_takes_the_store_entry_s_name_in_the_person_s_language_by_the_id_of_its_link_only()
    {
        var names = new Dictionary<string, JulOS.Store.AppSummary> { ["calendar"] = new("Kalender", "Calendar") };
        var linked = new DeskApp(App, "Calendar", "https://c.example.com/", "calendar", "calendar");
        var unlinked = new DeskApp(Other, "calendar", "https://d.example.com/", null, null);          // the name alone is never a match

        var tiles = DeskTiles.For(Snap(linked, unlinked), Person, "de", NoPictures, names);

        Assert.Equal("Kalender", tiles.Single(t => t.Id == App.ToString("D")).Name);
        Assert.Equal("calendar", tiles.Single(t => t.Id == Other.ToString("D")).Name);
        Assert.Equal("Calendar", DeskTiles.For(Snap(linked), Person, "en", NoPictures, names).Single(t => t.Id == App.ToString("D")).Name);
    }

    [Fact]
    public void Without_the_app_without_the_right_or_after_it_is_gone_the_built_in_tile_stays()
    {
        foreach (var (snap, person) in new[] { (Snap(), Person), (Snap(Machines()), Stranger), (Snap(Machines(null)), Person), (Snap(Machines("notes")), Person) })
        {
            var tile = Assert.Single(DeskTiles.For(snap, person, "en", NoPictures), t => t.Id == DeskTiles.MachinesPlace);
            Assert.Equal("/hosts", tile.Href);
        }
        Assert.DoesNotContain(DeskTiles.For(Snap(Machines()), Stranger, "en", NoPictures), t => t.Href.Contains("m.example.com"));
    }

    [Fact]
    public void Both_pinned_read_as_one_and_a_desk_without_the_app_is_left_as_it_is()
    {
        var own = App.ToString("D");
        var desk = DeskState.Empty with
        {
            Pinned = [DeskTiles.MachinesPlace, "julos.settings", own], Favourites = [own, DeskTiles.MachinesPlace],
            Folders = [new("a", [own, "x"]), new("b", [DeskTiles.MachinesPlace, "y"])], Icons = [new(DeskTiles.MachinesPlace, 0, 0), new(own, 1, 0)],
        };
        var read = DeskRedirect.Apply(desk, App);
        Assert.Equal([DeskTiles.MachinesPlace, "julos.settings"], read.Pinned);
        Assert.Equal([DeskTiles.MachinesPlace], read.Favourites);
        Assert.Equal(["y"], read.Folders[1].Apps);
        Assert.Single(read.Icons!);
        Assert.Same(desk, DeskRedirect.Apply(desk, null));
        Assert.True(DeskRedirect.TakesAway("pin", DeskTiles.MachinesPlace, null, on: false));
        Assert.False(DeskRedirect.TakesAway("pin", DeskTiles.MachinesPlace, null, on: true));
    }

    [Fact]
    public void The_address_stands_behind_a_name_only_where_the_person_sees_it_twice()
    {
        var one = new DeskApp(App, "Notes (a.example.com)", "https://a.example.com/");
        var two = new DeskApp(Other, "Notes", "https://b.example.com/");
        static string[] Names(IEnumerable<AppEntry> tiles) => [.. tiles.Where(t => t.Href.StartsWith("https", StringComparison.Ordinal)).Select(t => t.Name)];
        Assert.Equal(["Notes"], Names(DeskTiles.For(Snap(one), Person, "en", NoPictures)));
        Assert.Equal(["Notes (a.example.com)", "Notes (b.example.com)"], Names(DeskTiles.For(Snap(one, two), Person, "en", NoPictures)));
        Assert.Equal("Notes (other)", AppNames.Plain("Notes (other)", "https://a.example.com/"));
    }

    [Fact]
    public void The_store_picture_is_the_owners_alone()
    {
        var snap = Snap(new DeskApp(App, "Thing", "https://t.example.com/", "thing", "thing")) with { Owner = Stranger };
        HashSet<string> pictures = ["thing"];
        Assert.Equal("/store/media/thing/icon", DeskTiles.For(snap, Stranger, "en", pictures).Single(t => t.Id == App.ToString("D")).ImageHref);
        Assert.Null(DeskTiles.For(snap, Person, "en", pictures).Single(t => t.Id == App.ToString("D")).ImageHref);
    }

    private static NoticeRow Row(long id, string kind, string key, Guid? person = null) => new(id, person ?? Person, kind, key);

    private static long[] Gone(IReadOnlyList<NoticeRow> rows, Dictionary<string, string> offered, Dictionary<string, string>? jobs = null) =>
        [.. UpdateNotices.Stale(rows, offered, jobs ?? []).Select(r => r.Id).Order()];

    [Fact]
    public void A_newer_version_replaces_a_done_update_goes_and_other_notices_stay()
    {
        var offered = new Dictionary<string, string> { ["app:a"] = "2", ["app:b"] = "1" };
        NoticeRow[] rows = [Row(1, UpdateNotices.Available, "app:a@1"), Row(2, UpdateNotices.Available, "app:a@2"), Row(3, UpdateNotices.Available, "app:b@1"), Row(4, "app.notice", "app:a@1"), Row(5, UpdateNotices.Available, "app:a@1", Stranger)];
        Assert.Equal([1L, 5L], Gone(rows, offered));
        // done, or installed another way, or offered no more
        Assert.Equal([2L, 3L], Gone([rows[1], rows[2], rows[3]], []));
    }

    [Fact]
    public void The_notices_of_earlier_versions_are_tidied_by_the_same_rule()
    {
        var job = Guid.NewGuid().ToString("N");
        var jobs = new Dictionary<string, string> { [job] = "app:a" };
        Assert.Equal([1L, 7L], Gone([Row(1, UpdateNotices.Available, "app:a@1"), Row(2, UpdateNotices.DoneKind, job), Row(7, UpdateNotices.DoneKind, Guid.NewGuid().ToString("N"))], [], jobs));
        Assert.Equal([2L], Gone([Row(2, UpdateNotices.PutBackKind, job)], [], jobs));
        Assert.Empty(Gone([Row(2, UpdateNotices.PutBackKind, "app:a")], new() { ["app:a"] = "2" }));
    }

    [Fact]
    public async Task Only_the_id_kept_with_the_link_counts_and_who_has_no_right_never_learns_of_the_app()
    {
        await using var a = await AccessHost.StartAsync();
        var memory = a.Host.Kit.App.Services.GetRequiredService<DeskMemory>();
        Task Load() => memory.LoadAsync(a.Host.Data, CancellationToken.None);
        // the app says "rechner" of itself (its name, the claim of its connect), but the link holds no id
        await a.Host.Data.ExecAsync("""
            with c as (insert into connected_apps (id, origin, name, return_uri, scopes, key_hash, linked_at, client_id) values (gen_random_uuid(), 'https://second.example.com', 'rechner', 'https://second.example.com/back', array['signin'], 'x', now(), 'rechner') returning id)
            insert into app_links (connected_app_id, oidc_app_id, app_id, origin) select c.id, o.id, null, 'https://second.example.com' from c, oidc_apps o where o.redirect_uris[1] like 'https://second.example.com%'
            """, CancellationToken.None);
        await Load();
        var claimed = await a.GetAsync("/", a.Owner);
        Assert.Contains("href=\"/hosts\"", claimed.Html);
        Assert.Null(memory.MachinesAppFor(Import.OldInstall.OwnerId));

        await a.Host.Data.ExecAsync("update app_links set app_id = 'rechner' where origin = 'https://second.example.com'", CancellationToken.None);
        await Load();
        var owner = await a.GetAsync("/", a.Owner);
        Assert.DoesNotContain("href=\"/hosts\"", owner.Html);
        Assert.Contains("href=\"https://second.example.com/\"", owner.Html);

        // the member has no role in it: the pinned built-in tile stays what it was
        var pinned = await a.PostAsync("/", a.Member, null, ("kind", "pin"), ("value", DeskTiles.MachinesPlace), ("on", "1"));
        Assert.True((int)pinned.Status < 400);
        var member = await a.GetAsync("/", a.Member);
        Assert.Contains("href=\"/hosts\"", member.Html);
        Assert.DoesNotContain("second.example.com", member.Html);
        Assert.Null(memory.MachinesAppFor(Import.OldInstall.MemberId));

        await a.Host.Data.ExecAsync("update connected_apps set revoked_at = now() where origin = 'https://second.example.com'", CancellationToken.None);
        await Load();
        Assert.Contains("href=\"/hosts\"", (await a.GetAsync("/", a.Owner)).Html);
    }

    private const string Device = "AAAAAAAAAAAAAAAAAAAAAA";

    /// <summary>A second linked app that is the machines app, with a role in it for the member.</summary>
    private static async Task<AccessHost> WithMachinesAsync()
    {
        var a = await AccessHost.StartAsync();
        await a.Host.Data.ExecAsync("""
            with c as (insert into connected_apps (id, origin, name, return_uri, scopes, key_hash, linked_at) values (gen_random_uuid(), 'https://second.example.com', 'Second', 'https://second.example.com/back', array['signin'], 'x', now()) returning id)
            insert into app_links (connected_app_id, oidc_app_id, app_id, origin) select c.id, o.id, 'rechner', 'https://second.example.com' from c, oidc_apps o where o.redirect_uris[1] like 'https://second.example.com%'
            """, CancellationToken.None);
        await a.Host.Data.ExecAsync("insert into oidc_roles (app_id, user_id, role) values ($1, $2, 'member')", CancellationToken.None, AccessHost.SecondId, Import.OldInstall.MemberId);
        await a.Host.Kit.App.Services.GetRequiredService<DeskMemory>().LoadAsync(a.Host.Data, CancellationToken.None);
        return a;
    }

    [Fact]
    public async Task Only_the_menu_entry_is_hidden_and_the_machines_pages_still_answer()
    {
        await using var a = await WithMachinesAsync();
        var host = Guid.NewGuid();
        await a.Host.Data.ExecAsync("insert into hosts (id, user_id, name) values ($1, $2, 'Member Server')", CancellationToken.None, host, Import.OldInstall.MemberId);
        Assert.DoesNotContain("href=\"/hosts\"", (await a.GetAsync("/approvals", a.Member)).Html);
        foreach (var path in new[] { "/hosts", "/hosts/new", $"/hosts/{host:D}" })
            Assert.Equal((path, HttpStatusCode.OK), (path, (await a.GetAsync(path, a.Member)).Status));
        Assert.Contains("href=\"/hosts\"", (await a.GetAsync("/settings", a.Member)).Html);

        await a.Host.Data.ExecAsync("delete from oidc_roles where app_id = $1", CancellationToken.None, AccessHost.SecondId);
        await a.Host.Kit.App.Services.GetRequiredService<DeskMemory>().LoadAsync(a.Host.Data, CancellationToken.None);
        Assert.Contains("href=\"/hosts\"", (await a.GetAsync("/approvals", a.Member)).Html);
    }

    [Fact]
    public async Task With_the_app_the_machines_are_a_personal_area_of_the_settings_only_for_who_sees_it()
    {
        await using var a = await WithMachinesAsync();
        // the line under the area's name, which nothing else on a page says
        static bool Listed(string html) => html.Contains("Add, pair and rename") || html.Contains("Hinzuf\u00fcgen, koppeln und umbenennen") || html.Contains("Hinzuf&#xFC;gen, koppeln und umbenennen");
        var list = await a.GetAsync("/settings", a.Member);
        Assert.True(Listed(list.Html));
        // a wide screen goes from the list to the first area: the account, as before
        Assert.Equal("/account", System.Text.RegularExpressions.Regex.Match(list.Html, "data-first=\"([^\"]*)\"").Groups[1].Value);
        // and its side list, on the page of an area, has the machines too
        var area = await a.GetAsync("/account", a.Member);
        Assert.Equal(HttpStatusCode.OK, area.Status);
        Assert.True(Listed(area.Html));

        await a.Host.Data.ExecAsync("delete from oidc_roles where app_id = $1", CancellationToken.None, AccessHost.SecondId);
        await a.Host.Kit.App.Services.GetRequiredService<DeskMemory>().LoadAsync(a.Host.Data, CancellationToken.None);
        Assert.False(Listed((await a.GetAsync("/settings", a.Member)).Html));
        Assert.False(Listed((await a.GetAsync("/account", a.Member)).Html));
    }

    [Fact]
    public async Task A_window_of_the_machines_tile_goes_by_its_address_and_gets_nothing_by_its_id()
    {
        await using var a = await WithMachinesAsync();

        async Task<(string Html, string Policy)> DeskAsync(string app, string href)
        {
            var layout = System.Text.Json.JsonSerializer.Serialize(new[] { new { device = Device, windows = new[] { new { app, href, x = 0.1, y = 0.1, w = 0.5, h = 0.5, state = "tr" } } } });
            await a.Host.Data.ExecAsync("insert into user_settings (user_id, key, value) values ($1, 'desk.windows', $2::jsonb) on conflict (user_id, key) do update set value = excluded.value", CancellationToken.None, Import.OldInstall.MemberId, layout);
            using var request = new HttpRequestMessage(HttpMethod.Get, "/");
            var id = new Base.Service.AppId(JulOSHost.AppIdValue);
            request.Headers.Add("Cookie", Base.Service.Cookies.SessionName(id, https: false) + "=" + a.Member + "; " + Base.Service.DeviceMark.CookieName(id, https: false) + "=" + Device);
            using var response = await a.Host.Client.SendAsync(request);
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            return (await response.Content.ReadAsStringAsync(), string.Join(" ", response.Headers.GetValues("Permissions-Policy")));
        }

        // a reload keeps a page of the app's own address and nothing else; a local path or another site gets the app's start
        foreach (var (stored, shown) in new[] { ("https://second.example.com/m/1", "https://second.example.com/m/1"), ("/hosts", "https://second.example.com/"), ("https://other.example.com/", "https://second.example.com/") })
        {
            var desk = await DeskAsync(DeskTiles.MachinesPlace, stored);
            Assert.Contains($"data-app=\"julos.hosts\" data-href=\"{shown}\"", desk.Html);
            Assert.Contains("microphone=()", desk.Policy);
            Assert.DoesNotContain("data-asks", desk.Html);
        }
        // JulOS's own machines pages keep their window, under JulOS's id alone
        Assert.Contains("data-app=\"julos\" data-href=\"/hosts\"", (await DeskAsync("julos", "/hosts")).Html);
        Assert.DoesNotContain("data-href=\"https://second", (await DeskAsync("julos", "https://second.example.com/m/1")).Html);
    }
}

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
}

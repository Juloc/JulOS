using Base.Service;
using Base.Ui;
using JulOS.Hub;

namespace JulOS.Store;

/// <summary>
/// The store (docs/ON-BASE.md step 4, S4, decisions 37 to 40, 149 and 150): the banner of what is new or just updated at the very top, the search and the view (large or small), the categories as a row of chips with a colour each (several can be on) and the departments, each app
/// with its one key. Search, categories and view are parts of the address, so they work together without script. The installed apps and the administration have their own places in the store's side list. Where the docker app is not set or does not answer, the page says what is
/// missing and where to set it; it never shows a guess. The owner of the centre alone (decision 18); one service call.
/// </summary>
[Page("/store", HubPermissions.Centre)]
public sealed class StorePage(ReadStore read, TimeProvider clock) : Page
{
    /// <summary>What the address says of the list: the search, the chosen categories and the view.</summary>
    internal sealed record Asked(string Search, IReadOnlyList<string> Categories, string View)
    {
        public const string Large = "large", Small = "small";
    }

    private StoreView _view = new(null, null, "docker_off", null, false, false, [], []);
    private Asked _asked = new("", [], Asked.Large);

    public override async ValueTask Load(PageContext c)
    {
        var search = (c.Query("q") ?? "").Trim();
        _asked = new Asked(search.Length > 100 ? search[..100] : search, [.. c.QueryAll("cat").Select(StoreRules.CategoryOf).OfType<string>().Distinct(StringComparer.OrdinalIgnoreCase).Take(30)],
            c.Query("view") == Asked.Small ? Asked.Small : Asked.Large);
        var result = await c.Run(read, default);
        if (!result.Ok) { c.Fail(result.Error!); return; }
        _view = result.Value;
    }

    public override void Define(PageBody page)
    {
        // the page starts with the banner: the title is in the phone's bar and unseen for a screen reader (decision 150)
        page.Title("store.title").HeadInBar().SearchInPage();          // one search: the field in the page, no search key in the phone's bar
        if (_view.Problem is { } problem)
        {
            // the one thing to do next, in order: set the address, connect the docker app with the right "install", then it is reachable
            page.Add(new Card("store.setup",
                new Notice(problem == "docker_unreachable" ? "warn" : "info", new T(StoreRules.ProblemKey(problem))),
                new El(Tag.Div, new LinkButton("/store/admin", "store.settings", ButtonKind.Primary) { IconName = Ic.Sliders }, new LinkButton("/settings/connect", "store.connect", ButtonKind.Outline) { IconName = Ic.Key }).Class("cluster")));
            return;
        }
        if (!_view.CaddyConnected) page.Add(new Notice("info", new T("store.caddy_off")));
        if (_view.Apps.Count == 0) { page.Add(new Card("store.apps", new Muted(new T("store.apps_empty")))); return; }
        Shelves(page, _view.Apps, _asked, clock.GetUtcNow());
    }

    private static void Shelves(PageBody page, IReadOnlyList<StoreApp> apps, Asked asked, DateTimeOffset now)
    {
        // the banner belongs to the whole store: with a search or a category chosen the answer stands first
        if (asked.Search.Length == 0 && asked.Categories.Count == 0)
        {
            var news = apps.Select(a => (App: a, News: StoreShelves.News(a.About, now))).Where(x => x.News != AppNews.None)
                .OrderByDescending(x => x.News == AppNews.New ? x.App.About!.AddedAt : x.App.About!.UpdatedAt).Take(5).ToList();
            if (news.Count > 0) page.Add(new Markup((ref Html h) =>
            {
                var (language, isNew, updated) = (h.Texts.Language, h.Plain("store.hero.new"), h.Plain("store.hero.updated"));
                new HeroCarousel("store-hero", [.. news.Select(x => Slide(x.App, x.News == AppNews.New ? new MediaTag(isNew, IconName: "spark") : new MediaTag(updated, IconName: "upload"), language))]) { Seconds = 8 }.Write(ref h);
            }));
        }
        List<(string Name, string Value)> keep = [.. asked.Categories.Select(x => ("cat", x))];
        page.Add(new FilterBar("store.apps", "/store", [])
        {
            SearchValue = asked.Search, SearchPlaceholderKey = "store.find", Keep = keep,
            Views = new ViewSwitch("view", asked.View, new(Asked.Large, "store.view.large", "grid"), new(Asked.Small, "store.view.small", "list")),
        });
        if (Categories(apps, asked) is { } chips) page.Add(chips);
        var shelves = StoreShelves.Departments(apps.Where(a => StoreShelves.Matches(a, asked.Search, asked.Categories)));
        if (shelves.Count == 0) { page.Add(new Card("store.apps", new Muted(new T("store.no_match")))); return; }
        foreach (var shelf in shelves) page.Add(new Shelf(shelf, asked.View == Asked.Large, now));
    }

    /// <summary>The categories of the apps as chips with a symbol and a colour, several can be on: each chip is a link to the list with itself switched; null when no app names one.</summary>
    private static Chips? Categories(IReadOnlyList<StoreApp> apps, Asked asked)
    {
        var all = apps.Select(a => a.Category).OfType<string>().Concat(asked.Categories).Distinct(StringComparer.OrdinalIgnoreCase).Order(StringComparer.OrdinalIgnoreCase).ToList();
        if (all.Count == 0) return null;
        var path = "/store" + (asked.View == Asked.Small || asked.Search.Length > 0 ? "?" : "") + string.Join('&', new[]
        {
            asked.View == Asked.Small ? "view=small" : null, asked.Search.Length > 0 ? "q=" + Uri.EscapeDataString(asked.Search) : null,
        }.OfType<string>());
        return new Chips("store.category", [.. all.Select(x => new Chip(Chips.Toggle(path, "cat", asked.Categories, x), null, asked.Categories.Contains(x, StringComparer.OrdinalIgnoreCase), x, Symbol(x), Cat: StoreShelves.Tone(x, "")))]);
    }

    /// <summary>The symbol of a category by the common words for one, each its own; an unknown one has the neutral tag.</summary>
    internal static string Symbol(string category) => category.ToLowerInvariant() switch
    {
        "productivity" or "produktivität" => "check-circle",
        "files" or "dateien" => "folder",
        "media" or "medien" => "image",
        "communication" or "kommunikation" => "mail",
        "business" or "geschäft" or "firma" or "unternehmen" => "briefcase",
        "finance" or "finanzen" => "wallet",
        "developer" or "development" or "entwicklung" or "entwickler" => "terminal",
        "fun" or "games" or "spiele" or "unterhaltung" or "spaß" or "spass" => "gamepad",
        "health" or "gesundheit" => "heart",
        "home" or "household" or "haus" or "zuhause" or "haushalt" => "home",
        "monitoring" or "überwachung" => "activity",
        "tools" or "werkzeuge" => "scissors",
        "system" => "cpu",
        "websites" or "webseiten" => "globe",
        "security" or "sicherheit" => "shield",
        "network" or "netzwerk" => "wifi",
        "ai" or "ki" => "bot",
        "education" or "bildung" or "school" or "schule" => "school",
        "music" or "musik" => "music",
        _ => "tag",
    };

    private static MediaHero Slide(StoreApp a, MediaTag mark, string language)
    {
        var page = "/store/" + a.Id + "/install";
        var key = StoreShelves.Key(a);
        var primary = key == AppKey.Open ? new LinkButton(a.OpenAt!, "store.open", ButtonKind.Primary) { IconName = Ic.External, NewTab = true }
            : new LinkButton(page, key switch { AppKey.Install => "store.install", AppKey.Update => "store.update", _ => "store.details" }, ButtonKind.Primary) { IconName = key switch { AppKey.Install => "download", AppKey.Update => "upload", _ => Ic.Info } };
        var secondary = a.About?.Notes is null ? null : new LinkButton(page + "#notes", "store.whats_new", ButtonKind.Neutral) { IconName = Ic.Info };
        return StoreLook.Hero(a.Id, a.Label, a.Summary?.For(language) ?? "", a.Shots, a.Category, a.HasIcon, primary, secondary, a.Version is { } version ? [mark, new MediaTag("Version " + version)] : [mark]);
    }

    /// <summary>One department as a shelf, in the language of the page.</summary>
    private sealed class Shelf(Department department, bool large, DateTimeOffset now) : IComponent
    {
        public void Write(ref Html h)
        {
            var language = h.Texts.Language;
            var title = department.Kind == "source" ? h.Plain("store.shelf.source").Replace("{name}", department.Name, StringComparison.Ordinal) : h.Plain("store.shelf." + department.Kind);
            new AppShelf(title, [.. department.Apps.Select(a => Plate(a, language, large, now))]) { Note = h.Plain("store.shelf." + department.Kind + "_note"), Large = large }.Write(ref h);
        }
    }

    private static ShelfApp Plate(StoreApp a, string language, bool large, DateTimeOffset now)
    {
        List<Badge> tags = [];
        if (a.LastState == "running") tags.Add(new Badge("store.state.running", "wait"));
        else if (!a.Installed && a.Blocked is not null) tags.Add(new Badge("store.state.blocked", "danger"));
        else if (!a.Installed && a.Leftover) tags.Add(new Badge("store.state.leftover", "warn"));
        if (StoreShelves.UpdateReady(a)) tags.Add(new Badge("store.tag.update", "info"));
        else if (StoreShelves.News(a.About, now) == AppNews.New) tags.Add(new Badge("store.tag.new", "ok"));
        if (a.Grant is { Count: > 0 }) tags.Add(new Badge("store.tag.rights", "warn"));          // the one tap that grants them is on the app's page (decision 119)
        return new ShelfApp(a.Label, "/store/" + a.Id + "/install")
        {
            ImageHref = StoreLook.Picture(a.Id, a.HasIcon), Rounded = JulOS.Desktop.FamilyPictures.For(a.Id, null) is null, Line = a.Summary?.For(language),
            Preview = large && a.Shots is { Count: > 0 } shots ? StoreRules.MediaPath(a.Id, shots[0].N) : null, Tags = [.. tags], Action = StoreLook.Key(a),
        };
    }

    private static void State(ref Html h, InstallRow i) => Badge.Write(ref h, "store.job." + i.State, i.State == "done" ? "ok" : i.State == "failed" ? "danger" : "wait");

    /// <summary>The installs of the last days, also those of one app on its page.</summary>
    internal static readonly Column<InstallRow>[] Recent =
    [
        new("store.col.app", static (ref Html h, InstallRow i) => h.Text(i.Label)) { Link = static (ref Html h, InstallRow i) => h.SetUrl(Attr.Href, "/store/installs/", i.Id), Wrap = true },
        // one cell: a phone row puts a dot between cells, which stood stray before the state's badge
        new("store.col.what", static (ref Html h, InstallRow i) => { h.T("store.kind." + i.Kind); h.Text(" "); State(ref h, i); }),
        new("store.col.when", static (ref Html h, InstallRow i) => h.Text(h.When(i.StartedAt))) { From = ColumnFrom.M, PhoneHide = true },
    ];

    /// <summary>The same on the app's own page, without its name: a phone's row is the step (the link) with its state under it.</summary>
    internal static readonly Column<InstallRow>[] RecentOfOne =
    [
        new("store.col.what", static (ref Html h, InstallRow i) => h.T("store.kind." + i.Kind)) { Link = static (ref Html h, InstallRow i) => h.SetUrl(Attr.Href, "/store/installs/", i.Id), Wrap = true },
        new("store.col.state", State), Recent[^1],
    ];
}

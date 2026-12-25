using Base.Service;
using Base.Ui;
using JulOS.Links;
using JulOS.Hub;

namespace JulOS.Store;

/// <summary>
/// The store (docs/ON-BASE.md step 4, S4, decisions 37 to 40, 149 and 150): the banner of what is new or just updated at the very top, the search and the view (large or small), the categories as a row of chips with a colour each (several can be on) and the departments, each app
/// with its one key. Search, categories and view are parts of the address, so they work together without script. The installed apps and the administration have their own places in the store's side list. Where the docker app is not set or does not answer, the page says what is
/// missing and where to set it; it never shows a guess. The owner of the centre alone (decision 18); one service call.
/// </summary>
[Page("/store", HubPermissions.Centre)]
public sealed class StorePage(ReadStore read, TimeProvider clock, TextCatalog texts) : Page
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
        _asked = new Asked(search.Length > 100 ? search[..100] : search, [.. c.QueryAll("cat").Select(StoreRules.CategoryOf).OfType<string>().Select(StoreCategories.Key).Distinct(StringComparer.OrdinalIgnoreCase).Take(30)],
            c.Query("view") == Asked.Small ? Asked.Small : Asked.Large);
        var result = await c.Run(read, default);
        if (!result.Ok) { c.Fail(result.Error!); return; }
        _view = result.Value.In(StoreWords.LanguageOf(texts, c));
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
        if (_view.Apps.Any(a => a.Installed && !a.System && !a.RenewKeeps)) page.Add(new Muted(new T("store.renew_waits")));
        Shelves(page, _view, _asked, clock.GetUtcNow());
        page.Add(StoreKeys.Count(_view));
    }

    private static void Shelves(PageBody page, StoreView view, Asked asked, DateTimeOffset now)
    {
        var apps = view.Apps;
        // the banner belongs to the whole store: with a search or a category chosen the answer stands first
        if (asked.Search.Length == 0 && asked.Categories.Count == 0)
        {
            var news = apps.Select(a => (App: a, News: StoreShelves.News(a.About, now))).Where(x => x.News != AppNews.None)
                .OrderByDescending(x => x.News == AppNews.New ? x.App.About!.AddedAt : x.App.About!.UpdatedAt).Take(5).ToList();
            if (news.Count > 0) page.Add(new Markup((ref Html h) =>
            {
                var (language, isNew, updated) = (h.Texts.Language, h.Plain("store.hero.new"), h.Plain("store.hero.updated"));
                new HeroCarousel("store-hero", [.. news.Select(x => Slide(x.App, x.News == AppNews.New ? new MediaTag(isNew, IconName: "spark") : new MediaTag(updated, IconName: Ic.Refresh), language))]) { Seconds = 8 }.Write(ref h);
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
        var back = StoreKeys.Back(asked.Search, asked.Categories, asked.View);
        // a box of its own round the part: under a banner the page sets its spacing by margins, which the part (display: contents) does not take; inside the box the shelves keep the stack's gap
        page.Add(new El(Tag.Div, new SwapPart(StoreKeys.ShelvesPart, [.. shelves.Select(shelf => (IComponent)new Shelf(shelf, view, back, asked.View == Asked.Large, now))])).Class("stack"));
    }

    /// <summary>The categories of the apps as chips with a symbol and a colour, each in the person's language and in its order, several can be on: each chip is a link to the list with itself switched; null when no app names one.</summary>
    private static IComponent? Categories(IReadOnlyList<StoreApp> apps, Asked asked)
    {
        var all = apps.Select(a => a.Category).OfType<string>().Concat(asked.Categories).Select(StoreCategories.Key).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        if (all.Count == 0) return null;
        var path = "/store" + (asked.View == Asked.Small || asked.Search.Length > 0 ? "?" : "") + string.Join('&', new[]
        {
            asked.View == Asked.Small ? "view=small" : null, asked.Search.Length > 0 ? "q=" + Uri.EscapeDataString(asked.Search) : null,
        }.OfType<string>());
        return new Markup((ref Html h) =>
        {
            var named = new List<(string Name, string Key)>();
            foreach (var x in all) named.Add((StoreCategories.TextKey(x) is { } key ? System.Net.WebUtility.HtmlDecode(h.Plain(key)) : x, x));
            new Chips("store.category", [.. named.OrderBy(n => n.Name, StringComparer.OrdinalIgnoreCase).Select(n => new Chip(Chips.Toggle(path, "cat", asked.Categories, n.Key), null, asked.Categories.Contains(n.Key, StringComparer.OrdinalIgnoreCase),
                n.Name, StoreCategories.Symbol(n.Key), Cat: StoreShelves.Tone(n.Key, "")))]).Write(ref h);
        });
    }

    private static MediaHero Slide(StoreApp a, MediaTag mark, string language)
    {
        var page = "/store/" + a.Id + "/install";
        var key = StoreShelves.Key(a);
        var primary = key == AppKey.Update && !a.RenewKeeps ? StoreLook.UpdateOff(a.Id, ButtonKind.Primary)
            : key == AppKey.Open ? new LinkButton(a.OpenAt!, "store.open", ButtonKind.Primary) { IconName = Ic.Window, NewTab = true, InDesk = true }
            : new LinkButton(page, key switch { AppKey.Install => "store.install", AppKey.Update => "store.update", _ => "store.details" }, ButtonKind.Primary) { IconName = key switch { AppKey.Install => "download", AppKey.Update => Ic.Refresh, _ => Ic.Info } };
        var secondary = a.About?.Notes is null ? null : new LinkButton(page + "#notes", "store.whats_new", ButtonKind.Neutral) { IconName = Ic.Info };
        return StoreLook.Hero(a.Id, a.Label, a.Summary?.For(language) ?? "", a.Shots, a.Category, a.HasIcon, primary, secondary, a.Version is { } version ? [mark, new MediaTag("Version " + version)] : [mark]);
    }

    /// <summary>One department as a shelf, in the language of the page.</summary>
    private sealed class Shelf(Department department, StoreView view, IReadOnlyList<(string Name, string Value)> back, bool large, DateTimeOffset now) : IComponent
    {
        public void Write(ref Html h)
        {
            var language = h.Texts.Language;
            var title = department.Kind == "source" ? h.Plain("store.shelf.source").Replace("{name}", department.Name, StringComparison.Ordinal) : h.Plain("store.shelf." + department.Kind);
            new AppShelf(title, [.. department.Apps.Select(a => Plate(a, view, back, language, large, now))]) { Note = h.Plain("store.shelf." + department.Kind + "_note"), Large = large, TwoPlaces = true }.Write(ref h);
        }
    }

    private static ShelfApp Plate(StoreApp a, StoreView view, IReadOnlyList<(string Name, string Value)> back, string language, bool large, DateTimeOffset now)
    {
        List<Badge> tags = [];
        if (a.LastState == "running") tags.Add(new Badge("store.state.running", "wait"));
        else if (!a.Installed && a.Blocked is not null) tags.Add(new Badge("store.state.blocked", "danger"));
        else if (!a.Installed && a.Leftover) tags.Add(new Badge("store.state.leftover", "warn"));
        if (StoreShelves.UpdateReady(a)) tags.Add(new Badge("store.tag.update", "info"));
        else if (StoreShelves.News(a.About, now) == AppNews.New) tags.Add(new Badge("store.tag.new", "ok"));
        if (a.Grant is { Count: > 0 }) tags.Add(new Badge(a.Grant is [LinkRules.Google] ? "store.need.google" : "store.tag.rights", "warn"));          // the words of the mark: a key on a phone is round          // the one tap that grants them is on the app's page (decision 119)
        return new ShelfApp(a.Label, "/store/" + a.Id + "/install")
        {
            ImageHref = StoreLook.Picture(a.Id, a.HasIcon), Rounded = JulOS.Desktop.FamilyPictures.For(a.Id, null) is null, Line = a.Summary?.For(language),
            Preview = large && a.Shots is { Count: > 0 } shots ? StoreRules.MediaPath(a.Id, shots[0].N) : null, Tags = [.. tags], Action = StoreLook.Key(a, view, back),
            Actions = StoreLook.Actions(a, StoreLook.PlateMain(a, view), a.LastState == "running"), DangerInMenu = true,
        };
    }
}

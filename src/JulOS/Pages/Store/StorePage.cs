using System.Globalization;
using Base.Service;
using Base.Ui;
using JulOS.Hub;

namespace JulOS.Store;

/// <summary>
/// The store (docs/ON-BASE.md step 4, S4, decisions 37 to 40 and 149): the apps of the docker app's catalog as a hero of what is new or just updated, one line with search, categories and the view (large or small), and the departments, each app with its one key. Search, categories
/// and view are parts of the address, so they work together without script. Where the docker app is not set or does not answer, the page says what is missing and where to set it; it never shows a guess. The docker app does the work (<c>/api/install/v1</c>). The owner of the centre alone
/// (decision 18); one service call.
/// </summary>
[Page("/store", HubPermissions.Centre)]
public sealed class StorePage(ReadStore read, TimeProvider clock) : Page
{
    /// <summary>What the address says of the list: the search, the chosen categories and the view.</summary>
    internal sealed record Asked(string Search, IReadOnlyList<string> Categories, string View)
    {
        public static readonly Asked Nothing = new("", [], Large);
        public const string Large = "large", Small = "small";
    }

    private StoreView _view = new(null, null, "docker_off", null, false, false, [], []);
    private Asked _asked = Asked.Nothing;

    public override async ValueTask Load(PageContext c)
    {
        var search = (c.Query("q") ?? "").Trim();
        _asked = new Asked(search.Length > 100 ? search[..100] : search, [.. c.QueryAll("cat").Select(StoreRules.CategoryOf).OfType<string>().Distinct(StringComparer.OrdinalIgnoreCase).Take(30)],
            c.Query("view") == Asked.Small ? Asked.Small : Asked.Large);
        var result = await c.Run(read, default);
        if (!result.Ok) { c.Fail(result.Error!); return; }
        _view = result.Value;
    }

    public override void Define(PageBody page) => Build(page, _view, _asked, clock.GetUtcNow());

    /// <summary>The page itself, also written under the settings dialog (<c>/store/settings</c> is a dialog over this page, user test 2026-12-12, #22).</summary>
    internal static void Build(PageBody page, StoreView view, Asked asked, DateTimeOffset now)
    {
        page.Title("store.title").Sub("store.intro");
        // one way to the settings: the head has it when the store works, the setup card has it when something is missing (user test 2026-12-12, #9)
        if (view.Problem is null) page.Action(new LinkButton("/store/settings", "store.settings", ButtonKind.Outline) { IconName = Ic.Sliders });
        if (view.Problem is { } problem)
        {
            // the one thing to do next, in order: set the address, connect the docker app with the right "install", then it is reachable
            page.Add(new Card("store.setup",
                new Notice(problem == "docker_unreachable" ? "warn" : "info", new T(StoreRules.ProblemKey(problem))),
                new El(Tag.Div, new LinkButton("/store/settings", "store.settings", ButtonKind.Primary) { IconName = Ic.Sliders }, new LinkButton("/settings/connect", "store.connect", ButtonKind.Outline) { IconName = Ic.Key }).Class("cluster")));
        }
        else
        {
            if (!view.CaddyConnected) page.Add(new Notice("info", new T("store.caddy_off")));
            if (view.Apps.Count == 0) page.Add(new Card("store.apps", new Muted(new T("store.apps_empty"))));
            else Shelves(page, view.Apps, asked, now);
        }
        if (view.Recent.Count > 0) page.Add(new FoldCard("store.history", new Table<InstallRow>(view.Recent, Recent, "store.recent_empty") { LabelKey = "store.recent" }) { Values = new Text(view.Recent.Count.ToString(CultureInfo.InvariantCulture)) });
    }

    private static void Shelves(PageBody page, IReadOnlyList<StoreApp> apps, Asked asked, DateTimeOffset now)
    {
        // the hero belongs to the whole store: with a search or a category chosen the answer stands first
        if (asked.Search.Length == 0 && asked.Categories.Count == 0)
        {
            var news = apps.Select(a => (App: a, News: StoreShelves.News(a.About, now))).Where(x => x.News != AppNews.None)
                .OrderByDescending(x => x.News == AppNews.New ? x.App.About!.AddedAt : x.App.About!.UpdatedAt).Take(5).ToList();
            if (news.Count > 0) page.Add(new Markup((ref Html h) =>
            {
                var (language, isNew, updated) = (h.Texts.Language, h.Plain("store.hero.new"), h.Plain("store.hero.updated"));
                new HeroCarousel("store-hero", [.. news.Select(x => Slide(x.App, x.News == AppNews.New ? new MediaTag(isNew, IconName: "spark", Dot: MediaDot.Ok) : new MediaTag(updated, IconName: "upload", Dot: MediaDot.Info), language))]) { Seconds = 8 }.Write(ref h);
            }));
        }
        var categories = apps.Select(a => a.Category).OfType<string>().Concat(asked.Categories).Distinct(StringComparer.OrdinalIgnoreCase).Order(StringComparer.OrdinalIgnoreCase)
            .Select(x => new Choice(x, "") { Text = x }).ToArray();
        page.Add(new FilterBar("store.apps", "/store", categories.Length == 0 ? [] : [FilterItem.Multi("cat", "store.category", categories, [.. asked.Categories])])
        {
            SearchValue = asked.Search, SearchPlaceholderKey = "store.find",
            Views = new ViewSwitch("view", asked.View, new(Asked.Large, "store.view.large", "grid"), new(Asked.Small, "store.view.small", "list")),
        });
        var shelves = StoreShelves.Departments(apps.Where(a => StoreShelves.Matches(a, asked.Search, asked.Categories)));
        if (shelves.Count == 0) { page.Add(new Card("store.apps", new Muted(new T("store.no_match")))); return; }
        foreach (var shelf in shelves) page.Add(new Shelf(shelf, asked.View == Asked.Large, now));
    }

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

    /// <summary>
    /// Repair and Uninstall of an installed app that is not a system app, one tap each: the button is the confirmation of the dangerous step (<see cref="PostButton.Confirms"/>, AUTH-15: the owner confirms who they are once, nothing asks twice). Uninstall keeps the data; "Uninstall and delete data" stands apart on the app's page.
    /// </summary>
    internal static IEnumerable<IComponent> Care(string app, bool system, bool mini)
    {
        if (system) yield break;
        yield return new PostButton("/store/" + app + "/reinstall", "store.repair") { Kind = ButtonKind.Outline, IconName = Ic.Refresh, Mini = mini, Confirms = Reinstall.Purpose };
        yield return new PostButton("/store/" + app + "/uninstall", "store.uninstall") { Kind = ButtonKind.Outline, IconName = Ic.Trash, Mini = mini, Confirms = UninstallApp.Purpose };
    }

    /// <summary>The installs of the last days, also those of one app on its page.</summary>
    internal static readonly Column<InstallRow>[] Recent =
    [
        new("store.col.app", static (ref Html h, InstallRow i) => h.Text(i.Label)) { Link = static (ref Html h, InstallRow i) => h.SetUrl(Attr.Href, "/store/installs/", i.Id), Wrap = true },
        new("store.col.what", static (ref Html h, InstallRow i) => h.T("store.kind." + i.Kind)),
        new("store.col.state", static (ref Html h, InstallRow i) => Badge.Write(ref h, "store.job." + i.State, i.State == "done" ? "ok" : i.State == "failed" ? "danger" : "wait")),
        new("store.col.when", static (ref Html h, InstallRow i) => h.Text(h.When(i.StartedAt))) { From = ColumnFrom.M, PhoneHide = true },
    ];
}

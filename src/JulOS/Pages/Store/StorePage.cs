using Base.Service;
using Base.Ui;
using JulOS.Hub;

namespace JulOS.Store;

/// <summary>
/// The store (docs/ON-BASE.md step 4, S4, decisions 37 to 40): the apps of the docker app's catalog, each with what JulOS knows of it (installed, linked, running, taken away), one click to install and the installs of the last days. Where the docker app is not set or does not answer, the
/// page says what is missing and where to set it; it never shows a guess. The docker app does the work (<c>/api/install/v1</c>); this page and the ones it leads to only ask, confirm and show. The owner of the centre alone (decision 18); one service call.
/// </summary>
[Page("/store", HubPermissions.Centre)]
public sealed class StorePage(ReadStore read) : Page
{
    private StoreView _view = new(null, null, "docker_off", null, false, false, [], []);

    /// <summary>The state of an app as one badge of its tile: the one thing that is going on with it (a running job, a block, the system mark, the link, the install, else "available").</summary>
    private static Badge State(StoreApp a) =>
        a.LastState == "running" ? new Badge("store.state.running", "wait")
        : a.Blocked is not null && !a.Installed ? new Badge("store.state.blocked", "danger")
        : a.System ? new Badge("store.state.system", "")
        : a.Linked ? new Badge("store.state.linked", "ok")
        : a.Installed ? new Badge("store.state.installed", "")
        : new Badge("store.state.available", "");

    /// <summary>The one button of a tile: Progress while a job runs, Open (a new tab, the origin of the install) for an installed app whose address is known, Install for an available one; none for a system app or one that cannot be installed now.</summary>
    private static IReadOnlyList<IComponent>? Button(StoreApp a)
    {
        if (a.System) return null;
        if (a.LastState == "running" && a.LastInstall is { } job) return [new LinkButton("/store/installs/" + job.ToString("D"), "store.progress", ButtonKind.Outline) { IconName = Ic.Clock, Mini = true }];
        if (a.Installed) return a.OpenAt is { } at ? [new LinkButton(at, "store.open", ButtonKind.Primary) { NewTab = true, Mini = true }] : null;
        return a.Blocked is null ? [new LinkButton("/store/" + a.Id + "/install", "store.install", ButtonKind.Primary) { IconName = Ic.Plus, Mini = true }] : null;
    }

    private static ListRow Tile(StoreApp a) =>
        new(new TileLead(a), new El(Tag.A, new Text(a.Label)).Set(Attr.Href, "/store/" + a.Id + "/install"), a.Summary is null ? null : new Summary(a.Summary), State(a)) { Extra = Button(a) };

    /// <summary>The symbol of the app in the round lead of a tile when the icon set has it, else the first letter of its name (KIT-04: only kit symbols, never a picture from another origin, SEC-02).</summary>
    private sealed class TileLead(StoreApp app) : IComponent
    {
        public void Write(ref Html h)
        {
            if (app.Symbol is { } symbol && IconSprite.Has(symbol)) { new Lead(symbol).Write(ref h); return; }
            h.Open(Tag.Span); h.Class("dot"u8); h.Set(Attr.AriaHidden, "true");
            var rune = app.Label.EnumerateRunes().FirstOrDefault(System.Text.Rune.IsLetterOrDigit);
            h.Text(rune.Value == 0 ? "\u00b7" : System.Text.Rune.ToUpperInvariant(rune).ToString());
            h.Close(Tag.Span);
        }
    }

    /// <summary>The sentence about the app in the language of the page, the other language when that one is missing.</summary>
    private sealed class Summary(AppSummary summary) : IComponent
    {
        public void Write(ref Html h) { if (summary.For(h.Texts.Language) is { } text) h.Text(text); }
    }

    private static readonly Column<InstallRow>[] Recent =
    [
        new("store.col.app", static (ref Html h, InstallRow i) => h.Text(i.Label)) { Link = static (ref Html h, InstallRow i) => h.SetUrl(Attr.Href, "/store/installs/", i.Id), Wrap = true },
        new("store.col.what", static (ref Html h, InstallRow i) => h.T("store.kind." + i.Kind)),
        new("store.col.state", static (ref Html h, InstallRow i) => Badge.Write(ref h, "store.job." + i.State, i.State == "done" ? "ok" : i.State == "failed" ? "danger" : "wait")),
        new("store.col.when", static (ref Html h, InstallRow i) => h.Text(h.When(i.StartedAt))) { From = ColumnFrom.M, PhoneHide = true },
    ];

    public override async ValueTask Load(PageContext c)
    {
        var result = await c.Run(read, default);
        if (!result.Ok) { c.Fail(result.Error!); return; }
        _view = result.Value;
    }

    public override void Define(PageBody page) => Build(page, _view);

    /// <summary>The page itself, also written under the settings dialog (<c>/store/settings</c> is a dialog over this page, user test 2026-12-12, #22).</summary>
    internal static void Build(PageBody page, StoreView _view)
    {
        page.Title("store.title").Sub("store.intro");
        // one way to the settings: the head has it when the store works, the setup card has it when something is missing (user test 2026-12-12, #9)
        if (_view.Problem is null) page.Action(new LinkButton("/store/settings", "store.settings", ButtonKind.Outline) { IconName = Ic.Sliders });
        if (_view.Problem is { } problem)
        {
            // the one thing to do next, in order: set the address, connect the docker app with the right "install", then it is reachable
            page.Add(new Card("store.setup",
                new Notice(problem == "docker_unreachable" ? "warn" : "info", new T(StoreRules.ProblemKey(problem))),
                new El(Tag.Div, new LinkButton("/store/settings", "store.settings", ButtonKind.Primary) { IconName = Ic.Sliders }, new LinkButton("/settings/connect", "store.connect", ButtonKind.Outline) { IconName = Ic.Key }).Class("cluster")));
        }
        else
        {
            if (!_view.CaddyConnected) page.Add(new Notice("info", new T("store.caddy_off")));
            // one tile per app (decision 116): its symbol, the name that leads to the app's page, one sentence, the state and one button
            page.Add(_view.Apps.Count == 0 ? new Card("store.apps", new Muted(new T("store.apps_empty"))) : new RowList(_view.Apps.Select(a => (IComponent)Tile(a))) { Variant = ListVariant.Tiles });
        }
        if (_view.Recent.Count > 0) page.Add(new FoldCard("store.history", new Table<InstallRow>(_view.Recent, Recent, "store.recent_empty") { LabelKey = "store.recent" }) { Values = new Text(_view.Recent.Count.ToString(System.Globalization.CultureInfo.InvariantCulture)) });
    }
}

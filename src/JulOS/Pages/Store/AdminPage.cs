using Base.Service;
using Base.Ui;
using JulOS.Hub;

namespace JulOS.Store;

/// <summary>
/// The administration of the store (decision 150): the sources (added, read anew and removed here, decision 156), who reaches a new app (saves at once), the connection to the docker app (one line with its state, open when it does not work) and, beside them on a wide screen, the history by days.
/// Saving the connection is a dangerous step (AUTH-15: the button is the confirmation). The owner of the centre alone; a visit of anybody else is a 403.
/// </summary>
[Page("/store/admin", HubPermissions.Centre, MaxBody = 8192)]
// 7 trips: the store's read (its batch and the docker app's key) and the sources' (the same once more, with a call to the docker app of its own)
[Budget(Trips = 7)]
public sealed class StoreAdminPage(ReadStore readStore, ReadStoreSources readSources, SetStoreSettings set, SetDefaultAccess setAccess, FetchStoreSource fetch, TextCatalog texts) : Page
{
    private StoreView _store = new(null, null, "docker_off", null, false, false, [], []);
    private StoreSourcesView _sources = new(null, null);
    private bool _fetching;

    public override async ValueTask Load(PageContext c)
    {
        var store = await c.Run(readStore, default);
        if (!store.Ok) { c.Fail(store.Error!); return; }
        _store = store.Value.In(StoreWords.LanguageOf(texts, c));
        if (_store.Problem is not null) return;          // the docker app does not answer: it is not asked a second time
        var sources = await c.Run(readSources, default);
        if (sources.Ok) _sources = sources.Value;
    }

    public override async ValueTask<PageResult> Post(PageContext c, FormData form)
    {
        // three forms on one page: a source is read anew (from its "⋮"), who reaches a new app saves at once, and the connection is its own dangerous step
        if (form.Get("part") == "fetch")
        {
            _fetching = true;
            var read = await c.Run(fetch, new SourceKeyInput(Guid.TryParse(form.Get("source"), out var id) ? id : Guid.Empty));
            return read.Ok ? PageResult.Redirect("/store/admin", read.Value ? "store.source_read" : "store.source_unread_now") : PageResult.Again(read.Error!);
        }
        if (form.Get("part") == "access")
        {
            var saved = await c.Run(setAccess, new DefaultAccessInput(form.Get("default_access")));
            return saved.Ok ? PageResult.Redirect("/store/admin", "store.saved") : PageResult.Again(saved.Error!);
        }
        var result = await c.Run(set, new StoreSettingsInput(form.Get("docker_origin"), form.Get("hub_inner")));
        return result.Ok ? PageResult.Redirect("/store/admin", "store.saved") : PageResult.Again(result.Error!);
    }

    public override void Define(PageBody page)
    {
        const string id = "store-form";
        page.Title("store.admin_title");
        // the key is there only where it does something: a list was given (a docker app with the door that knows this person)
        if (_sources.Sources is not null)
            page.Add(new ActionBar(null, null, new LinkButton("/store/admin/sources/new", "store.source_add", ButtonKind.Primary) { IconName = Ic.Plus, Dialog = true }));
        var settingsProblem = _fetching ? null : Form.Problem;
        List<IComponent> left = [], right = [];
        if (_store.Problem is { } problem) left.Add(new Notice(problem == "docker_unreachable" ? "warn" : "info", new T(StoreRules.ProblemKey(problem))));
        if (_fetching) left.Add(new ProblemNotice(Form.Problem));
        if (_sources.Problem is { } refused) left.Add(new Notice("warn", new T("err.store." + refused)));
        left.Add(_sources.Sources is { } sources ? new SourceRows(sources) : new NamedSources(_store.Apps));
        left.Add(new Card("store.new_apps",
            new El(Tag.Div, new Form("/store/admin",
                new HiddenField("part", "access"),
                new ChoiceTiles("default_access", "store.default_access", Form,
                    [new Tile(StoreAccess.Protected, "store.access.protected", "store.access.admins_only"), new Tile(StoreAccess.Home, "store.access.home", "store.access.home_line")], _store.DefaultAccess)) { Autosave = true },
            new Muted(new T("store.home_note"))).Class("stack")));
        left.Add(new FoldCard("store.connection_fold",
            new Muted("store.settings_text"),
            new ProblemNotice(settingsProblem),
            new Form("/store/admin",
                new FormControl("docker_origin", "store.docker_origin", Form, maxLength: 200, start: _store.DockerOrigin ?? "").Hint("store.docker_origin_hint").Hints("off").Raw(),
                new FormControl("hub_inner", "store.hub_inner", Form, maxLength: 200, start: _store.HubInner ?? "").Hint("store.hub_inner_hint").Hints("off").Raw()) { Id = id, Confirms = SetStoreSettings.Purpose },
            new El(Tag.Div, new Button("common.save") { FormId = id, IconName = Ic.Check }, new LinkButton("/settings/connect", "store.connect", ButtonKind.Outline) { IconName = Ic.Key }).Class("cluster"))
        {
            SubKey = _store.Problem is null ? "store.conn_ok" : StoreRules.ProblemKey(_store.Problem), Open = _store.Problem is not null || settingsProblem is not null,
        });
        if (_store.Recent.Count > 0)
        {
            var apps = _store.Apps;
            right.Add(new Card("store.history", new StoreHistory(_store.Recent, app => StoreLook.Picture(app, apps.Any(a => a.Id == app && a.HasIcon))) { Wide = true }));
        }
        // two equal columns where there is room (base: from about 1100 px), one below
        page.Add(new PanelGrid(new El(Tag.Div, [.. left]).Class("stack"), new El(Tag.Div, [.. right]).Class("stack")) { Two = true });
    }

    /// <summary>"2 apps" in the language of the page.</summary>
    private static Badge Count(ref Html h, int n) =>
        Badge.OfText(System.Net.WebUtility.HtmlDecode(n == 1 ? h.Plain("store.source_app_one") : h.Plain("store.source_apps").Replace("{count}", n.ToString(System.Globalization.CultureInfo.InvariantCulture), StringComparison.Ordinal)), BadgeKind.Info);

    /// <summary>The sources as the docker app keeps them: one card of rows with the letter, the name, how many apps beside it (or that it could not be read), the whole address and the keys of each (base <see cref="RowKeys"/>: "Load again" and "Show its apps" where the row is wide, "Remove" always in the "⋯"). Words of the docker app, written as text.</summary>
    private sealed class SourceRows(IReadOnlyList<StoreSource> sources) : IComponent
    {
        public void Write(ref Html h)
        {
            if (sources.Count == 0) { new Card("store.sources", new Muted(new T("store.sources_empty"))).Write(ref h); return; }
            var rows = new List<IComponent>(sources.Count);
            foreach (var s in sources.OrderBy(s => s.Name, StringComparer.OrdinalIgnoreCase))
            {
                var id = s.Id.ToString("D");
                List<MenuItem> more = [];
                if (s.Apps > 0) more.Add(MenuItem.Link("store.source_show", "/store?q=" + Uri.EscapeDataString(s.Name), "grid"));
                more.Add(MenuItem.Link("store.remove", "/store/admin/sources/" + id + "/remove", Ic.Trash, danger: true, dialog: true));
                var name = new El(Tag.Span, new Text(s.Name + " "), s.Failed ? new Badge("store.source_unread", "danger") : Count(ref h, s.Apps)).Class("line");
                rows.Add(new ListRow(new AppLead(s.Name), name, new Muted(new Text(s.Url)), new RowKeys(s.Name, MenuItem.Post("store.source_fetch", "/store/admin", Ic.Refresh, false, ("part", "fetch"), ("source", id)), [.. more])));
            }
            new Card("store.sources", new RowList(rows)) { Flush = true }.Write(ref h);
        }
    }

    /// <summary>Without a list (a docker app without the door, or a refusal): the sources the entries of the list name, each leading to its apps.</summary>
    private sealed class NamedSources(IReadOnlyList<StoreApp> apps) : IComponent
    {
        public void Write(ref Html h)
        {
            var sources = apps.Where(a => a.Foreign && a.About?.Source is not null).GroupBy(a => a.About!.Source!, StringComparer.OrdinalIgnoreCase).OrderBy(g => g.Key, StringComparer.OrdinalIgnoreCase).ToList();
            if (sources.Count == 0) { new Card("store.sources", new Muted(new T("store.sources_none"))).Write(ref h); return; }
            var rows = new List<ShelfApp>(sources.Count);
            foreach (var g in sources)
                rows.Add(new ShelfApp(g.Key, "/store?q=" + Uri.EscapeDataString(g.Key)) { Line = g.Select(a => a.About!.SourceUrl).FirstOrDefault(u => u is not null), Tags = [Count(ref h, g.Count())] });
            new AppShelf(h.Plain("store.sources"), rows) { OneColumn = true }.Write(ref h);
        }
    }
}

/// <summary>The old address of the settings (decision 150): they stand on the administration now.</summary>
[Page("/store/settings", HubPermissions.Centre)]
public sealed class StoreSettingsPage : Page
{
    public override ValueTask Load(PageContext c)
    {
        c.Redirect("/store/admin");
        return ValueTask.CompletedTask;
    }

    public override void Define(PageBody page) { }
}

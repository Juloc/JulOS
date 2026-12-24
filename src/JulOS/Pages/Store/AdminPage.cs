using Base.Service;
using Base.Ui;
using JulOS.Hub;

namespace JulOS.Store;

/// <summary>
/// The administration of the store (decision 150): the sources, who reaches a new app (saves at once), the connection to the docker app (one line with its state, open when it does not work) and, beside them on a wide screen, the history by days. Adding and removing a source is done in the docker app (its
/// door for the store has no call for it). Saving the connection is a dangerous step (AUTH-15: the button is the confirmation). The owner of the centre alone; a visit of anybody else is a 403.
/// </summary>
[Page("/store/admin", HubPermissions.Centre, MaxBody = 8192)]
[Budget(Trips = 5)]
public sealed class StoreAdminPage(ReadStore readStore, ReadStoreSettings read, SetStoreSettings set, SetDefaultAccess setAccess) : Page
{
    private StoreSettingsInput _settings = new(null, null);
    private StoreView _store = new(null, null, "docker_off", null, false, false, [], []);

    public override async ValueTask Load(PageContext c)
    {
        var result = await c.Run(read, default);
        if (!result.Ok) { c.Fail(result.Error!); return; }
        _settings = result.Value;
        var store = await c.Run(readStore, default);
        if (store.Ok) _store = store.Value;
    }

    public override async ValueTask<PageResult> Post(PageContext c, FormData form)
    {
        // two forms on one page: who reaches a new app saves at once; the connection is its own dangerous step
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
        var docker = _settings.DockerOrigin;
        // the one action of this page stands in its bar; the docker app's own page adds a source (its door for the store has no call for it)
        if (docker is not null) page.Add(new ActionBar(null, null, new LinkButton(docker + "/install/sources", "store.source_add", ButtonKind.Primary) { IconName = Ic.Plus, NewTab = true }));
        List<IComponent> left = [], right = [];
        if (_store.Problem is { } problem) left.Add(new Notice(problem == "docker_unreachable" ? "warn" : "info", new T(StoreRules.ProblemKey(problem))));
        left.Add(new Sources(_store.Apps));
        left.Add(new Card("store.new_apps",
            new El(Tag.Div, new Form("/store/admin",
                new HiddenField("part", "access"),
                new ChoiceTiles("default_access", "store.default_access", Form,
                    [new Tile(StoreAccess.Protected, "store.access.protected", "store.access.admins_only"), new Tile(StoreAccess.Home, "store.access.home", "store.access.home_line")], _store.DefaultAccess)) { Autosave = true },
            new Muted(new T("store.home_note"))).Class("stack")));
        left.Add(new FoldCard("store.connection_fold",
            new Muted("store.settings_text"),
            new ProblemNotice(Form.Problem),
            new Form("/store/admin",
                new FormControl("docker_origin", "store.docker_origin", Form, maxLength: 200, start: _settings.DockerOrigin ?? "").Hint("store.docker_origin_hint").Hints("off").Raw(),
                new FormControl("hub_inner", "store.hub_inner", Form, maxLength: 200, start: _settings.HubInner ?? "").Hint("store.hub_inner_hint").Hints("off").Raw()) { Id = id, Confirms = SetStoreSettings.Purpose },
            new El(Tag.Div, new Button("common.save") { FormId = id, IconName = Ic.Check }, new LinkButton("/settings/connect", "store.connect", ButtonKind.Outline) { IconName = Ic.Key }).Class("cluster"))
        {
            SubKey = _store.Problem is null ? "store.conn_ok" : StoreRules.ProblemKey(_store.Problem), Open = _store.Problem is not null || Form.Problem is not null,
        });
        if (_store.Recent.Count > 0)
        {
            var apps = _store.Apps;
            right.Add(new Card("store.history", new StoreHistory(_store.Recent, app => StoreLook.Picture(app, apps.Any(a => a.Id == app && a.HasIcon)))));
        }
        // two columns once there is room (app.css), one below; never stretched over a very wide screen
        page.Add(new El(Tag.Div, new El(Tag.Div, new El(Tag.Div, [.. left]).Class("stack"), new El(Tag.Div, [.. right]).Class("stack")).Class("store-cols")).Class("store-wide"));
    }

    /// <summary>The sources the entries of the list name, as plates in a well: the name (it leads to the source's apps in the store), its address when the docker app says it, how many apps it brings.</summary>
    private sealed class Sources(IReadOnlyList<StoreApp> apps) : IComponent
    {
        public void Write(ref Html h)
        {
            var sources = apps.Where(a => a.Foreign && a.About?.Source is not null).GroupBy(a => a.About!.Source!, StringComparer.OrdinalIgnoreCase).OrderBy(g => g.Key, StringComparer.OrdinalIgnoreCase).ToList();
            if (sources.Count == 0) { new Card("store.sources", new Muted(new T("store.sources_none"))).Write(ref h); return; }
            var (one, many) = (h.Plain("store.source_app_one"), h.Plain("store.source_apps"));
            var rows = new List<ShelfApp>(sources.Count);
            foreach (var g in sources)
            {
                var n = g.Count();
                rows.Add(new ShelfApp(g.Key, "/store?q=" + Uri.EscapeDataString(g.Key))
                {
                    Line = g.Select(a => a.About!.SourceUrl).FirstOrDefault(u => u is not null),
                    Tags = [Badge.OfText(n == 1 ? one : many.Replace("{count}", n.ToString(System.Globalization.CultureInfo.InvariantCulture), StringComparison.Ordinal), BadgeKind.Info)],
                });
            }
            new AppShelf(h.Plain("store.sources"), rows).Write(ref h);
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

using Base.Service;
using Base.Ui;
using JulOS.Hub;

namespace JulOS.Store;

/// <summary>
/// The administration of the store (decision 150): three cards, the sources, who reaches a new app (saves at once) and the history, and at the end the connection to the docker app, folded away unless it does not work. Adding and removing a source is done in the docker app (its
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
        if (_store.Problem is { } problem) page.Add(new Notice(problem == "docker_unreachable" ? "warn" : "info", new T(StoreRules.ProblemKey(problem))));
        page.Add(Sources(_store.Apps, _settings.DockerOrigin));
        page.Add(new Card("store.new_apps",
            new Form("/store/admin",
                new HiddenField("part", "access"),
                new ChoiceTiles("default_access", "store.default_access", Form,
                    [new Tile(StoreAccess.Protected, "store.access.protected", "store.access.protected_line"), new Tile(StoreAccess.Home, "store.access.home", "store.access.home_line")], _store.DefaultAccess)) { Autosave = true }));
        if (_store.Recent.Count > 0) page.Add(new Card("store.history", new Table<InstallRow>(_store.Recent, StorePage.Recent, "store.recent_empty") { LabelKey = "store.recent" }));
        page.Add(new FoldCard("store.connection_fold",
            new Muted("store.settings_text"),
            new ProblemNotice(Form.Problem),
            new Form("/store/admin",
                new FormControl("docker_origin", "store.docker_origin", Form, maxLength: 200, start: _settings.DockerOrigin ?? "").Hint("store.docker_origin_hint").Hints("off").Raw(),
                new FormControl("hub_inner", "store.hub_inner", Form, maxLength: 200, start: _settings.HubInner ?? "").Hint("store.hub_inner_hint").Hints("off").Raw()) { Id = id, Confirms = SetStoreSettings.Purpose },
            new El(Tag.Div, new Button("common.save") { FormId = id, IconName = Ic.Check }, new LinkButton("/settings/connect", "store.connect", ButtonKind.Outline) { IconName = Ic.Key }).Class("cluster")) { Open = _store.Problem is not null || Form.Problem is not null });
    }

    /// <summary>The sources the entries of the list name, with their address when the docker app says it and how many apps each brings, and the way to the docker app's own page where they are added.</summary>
    private static Card Sources(IReadOnlyList<StoreApp> apps, string? docker)
    {
        var sources = apps.Where(a => a.Foreign && a.About?.Source is not null).GroupBy(a => a.About!.Source!, StringComparer.OrdinalIgnoreCase).OrderBy(g => g.Key, StringComparer.OrdinalIgnoreCase).ToList();
        var rows = sources.Select(g => (IComponent)new ListRow(new Lead("globe"), new Text(g.Key),
            g.Select(a => a.About!.SourceUrl).FirstOrDefault(u => u is not null) is { } url ? new Text(url) : null,
            new Say("store.source_apps", ("count", g.Count().ToString(System.Globalization.CultureInfo.InvariantCulture)))));
        List<IComponent> parts = [sources.Count > 0 ? new RowList(rows) : new Muted(new T("store.sources_none")), new Muted(new T("store.sources_add"))];
        if (docker is not null) parts.Add(new El(Tag.Div, new LinkButton(docker + "/install/sources", "store.sources_open", ButtonKind.Outline) { IconName = Ic.External, NewTab = true }).Class("cluster"));
        return new Card("store.sources", [.. parts]);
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

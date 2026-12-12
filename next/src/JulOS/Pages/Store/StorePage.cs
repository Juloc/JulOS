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

    private static readonly Column<StoreApp>[] Apps =
    [
        new("store.col.app", static (ref Html h, StoreApp a) => h.Text(a.Label)) { Link = static (ref Html h, StoreApp a) => h.SetUrl(Attr.Href, "/store/", a.Id, "/install"), Wrap = true },
        new("store.col.version", static (ref Html h, StoreApp a) => h.Text(a.Version ?? "")) { From = ColumnFrom.M, PhoneHide = true },
        new("store.col.state", static (ref Html h, StoreApp a) => State(ref h, a)),
        new("store.col.reach", static (ref Html h, StoreApp a) => h.T(a.Reach == StoreRules.Internet ? "store.reach.internet" : "store.reach.home")) { From = ColumnFrom.L, PhoneHide = true },
    ];

    private static void State(ref Html h, StoreApp a)
    {
        if (a.System) Badge.Write(ref h, "store.state.system", "");
        if (a.LastState == "running") Badge.Write(ref h, "store.state.running", "wait");
        else if (a.Blocked is not null && !a.Installed) Badge.Write(ref h, "store.state.blocked", "danger");
        else if (a.Linked) Badge.Write(ref h, "store.state.linked", "ok");
        else if (a.Installed) Badge.Write(ref h, "store.state.installed", "");
        else Badge.Write(ref h, "store.state.available", "");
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
            page.Add(new Card("store.apps", new Table<StoreApp>(_view.Apps, Apps, "store.apps_empty")
            {
                LabelKey = "store.apps",
                Actions = static (ref Html h, StoreApp a) =>
                {
                    if (a.LastState == "running" && a.LastInstall is { } job) RowAction.Link(ref h, "/store/installs/", job, "", "store.progress", Ic.Clock, RowKind.Main);
                    else if (!a.Installed) { if (a.Blocked is null) RowAction.Link(ref h, "/store/", a.Id, "/install", "store.install", Ic.Plus, RowKind.Main); }
                    else if (!a.System)
                    {
                        RowAction.Link(ref h, "/store/", a.Id, "/reinstall", "store.reinstall", Ic.Refresh, RowKind.Quiet);
                        RowAction.Link(ref h, "/store/", a.Id, "/uninstall", "store.uninstall", Ic.Trash, RowKind.Danger);
                    }
                },
            }) { Flush = true });
        }
        if (_view.Recent.Count > 0) page.Add(new Card("store.recent", new Table<InstallRow>(_view.Recent, Recent, "store.recent_empty") { LabelKey = "store.recent" }) { Flush = true });
    }
}

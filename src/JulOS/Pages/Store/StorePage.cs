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

    /// <summary>The state of an app as one badge of its tile: the one thing that is going on with it (a running job, a block, what is left of it, the link, the system mark, the install, else "available").</summary>
    private static Badge State(StoreApp a) =>
        a.LastState == "running" ? new Badge("store.state.running", "wait")
        : a.Blocked is not null && !a.Installed ? new Badge("store.state.blocked", "danger")
        : a.Leftover && !a.Installed ? new Badge("store.state.leftover", "warn")
        : a.Linked ? new Badge("store.state.linked", "ok")
        : a.System ? new Badge("store.state.system", "")
        : a.Installed ? new Badge("store.state.installed", "")
        : new Badge("store.state.available", "");

    /// <summary>The state badge, and next to it the badge of a foreign app (an app of another platform, not of the app family: decision 129).</summary>
    private sealed class StateBadges(StoreApp a) : IComponent
    {
        public void Write(ref Html h)
        {
            var plain = !a.Installed && !a.Linked && !a.System && !a.Leftover && a.Blocked is null && a.LastState != "running";
            if (!(a.Foreign && plain)) State(a).Write(ref h);       // "Available" says nothing beside "Foreign app" and the Install button
            if (a.Foreign) Badge.Write(ref h, "store.state.foreign", "info");
        }
    }

    /// <summary>
    /// What a tile gives to press (decision 118, the owner: one tap): Progress while a job runs; for an app that is installed and linked, Open (a new tab) when its address is known, Repair and Uninstall (one tap each, not for a system app); installed and not linked, Connect too (the app runs, it only needs its link; not for JulOS, the docker app
    /// and Caddy, and never for a foreign app); not installed (a system app or not, a leftover too), Install unless the docker app blocks it. Install and Connect are small forms (token and origin like every form, they work without script) that start the job AT ONCE with
    /// the proposed address; before them stands what the app gets, the strong rights marked. Nothing is asked: only a step that loses data asks (reinstall, uninstall).
    /// </summary>
    private static IReadOnlyList<IComponent>? Button(StoreApp a)
    {
        if (a.LastState == "running" && a.LastInstall is { } job) return [new LinkButton("/store/installs/" + job.ToString("D"), "store.progress", ButtonKind.Outline) { IconName = Ic.Clock, Mini = true }];
        if (!a.Installed) return a.Blocked is null ? [.. a.Foreign ? [] : new IComponent[] { new RightsLine(a.Rights) }, new PostButton("/store/" + a.Id + "/install", "store.install") { Kind = ButtonKind.Primary, IconName = Ic.Plus, Fields = [("quick", "1")] }] : null;          // a foreign app gets no family rights: no line of them (decision 129)
        // installed (decision 144, the owner: install, repair and uninstall are one tap each): Open, Repair, Uninstall; a family app that no link names also gets Connect (never a foreign one: it has no family link); a system app gets no Repair and no Uninstall
        List<IComponent> tools = [];
        if (!a.Linked && !a.Foreign && StoreRules.Connectable(a.Id)) tools.AddRange([new RightsLine(a.Rights), new PostButton("/store/" + a.Id + "/connect", "store.connect_app") { Kind = ButtonKind.Primary, IconName = Ic.Link, Fields = [("quick", "1")] }]);
        // linked: when the app declares strong rights its link does not hold, the one tap that grants them (decision 119); the owner sees which before he taps
        if (a.Grant is { Count: > 0 } grant) tools.AddRange([new GrantLine(grant), new PostButton("/store/" + a.Id + "/grant", "store.grant") { Kind = ButtonKind.Outline, IconName = Ic.Key }]);
        if (a.OpenAt is { } at) tools.Add(new LinkButton(at, "store.open", ButtonKind.Primary) { NewTab = true, Mini = true });
        tools.AddRange(Care(a.Id, a.System, mini: true));
        return tools.Count == 0 ? null : tools;
    }

    /// <summary>
    /// Repair and Uninstall of an installed app that is not a system app, one tap each: the button is the confirmation of the dangerous step (<see cref="PostButton.Confirms"/>, AUTH-15: the owner confirms who they are once, nothing asks twice). Uninstall keeps the data; "Uninstall and delete data" is not here (it stands apart on the app's page).
    /// The same two on the tile and on the app's page (<see cref="InstallPage"/>).
    /// </summary>
    internal static IEnumerable<IComponent> Care(string app, bool system, bool mini)
    {
        if (system) yield break;
        yield return new PostButton("/store/" + app + "/reinstall", "store.repair") { Kind = ButtonKind.Outline, IconName = Ic.Refresh, Mini = mini, Confirms = Reinstall.Purpose };
        yield return new PostButton("/store/" + app + "/uninstall", "store.uninstall") { Kind = ButtonKind.Outline, IconName = Ic.Trash, Mini = mini, Confirms = UninstallApp.Purpose };
    }

    /// <summary>The strong rights the link does not hold yet, as warn badges ("Not given yet: Vault, Agents"): the words of the tap beside it.</summary>
    private sealed class GrantLine(IReadOnlyList<string> rights) : IComponent
    {
        public void Write(ref Html h) => new Muted(new Markup(Line)).Write(ref h);

        private void Line(ref Html h)
        {
            h.T("store.grant_line"); h.Text(" ");
            foreach (var r in rights) Badge.Write(ref h, "store.right." + r, "warn");
        }
    }

    /// <summary>The rights an install or a connect will give, as a small line of words ("Gets: Sign-in, Tools, Notices"); a strong one is a warn badge. The same list the code is made from (<see cref="StoreRules.RightsFor"/>; the AI entry shows on the job page, which knows if the AI app is connected).</summary>
    private sealed class RightsLine(IReadOnlyList<string>? rights) : IComponent
    {
        public void Write(ref Html h)
        {
            if (rights is not { Count: > 0 }) return;
            new Muted(new Markup(Line)).Write(ref h);
        }

        private void Line(ref Html h)
        {
            h.T("store.rights_line"); h.Text(" ");
            var first = true;
            foreach (var r in rights ?? [])
            {
                if (!first && !StoreRules.IsStrong(r)) h.Text(", ");
                first = false;
                if (StoreRules.IsStrong(r)) Badge.Write(ref h, "store.right." + r, "warn");
                else h.T("store.right." + r);
            }
        }
    }

    private static ListRow Tile(StoreApp a) =>
        new(StoreFacts.TileLead(a), new El(Tag.A, new Text(a.Label)).Set(Attr.Href, "/store/" + a.Id + "/install"), a.Summary is null ? null : new Summary(a.Summary), a.Foreign ? new StateBadges(a) : State(a)) { Extra = Button(a) };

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

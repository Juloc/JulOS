using Base.Service;
using Base.Ui;
using JulOS.Hub;

namespace JulOS.Store;

/// <summary>
/// The page of one app of the store, and its one click (decision 37): JulOS proposes the address (the docker app and Caddy: the app's id, a number when it is taken) and how the app is reached (the catalog's default, none is "home"); the owner may change the address and then
/// presses Install ONCE. Before he does, the page lists the rights the app will get in plain words, the strong ones marked (decision 117). The post asks the owner to confirm who they are (AUTH-15: the proof is used up and the post is run again after it), makes the install code, starts
/// the job at the docker app and leads on to the page of the job. For an app that is installed already the page is its own page: reinstall, uninstall and, while no link names it, Connect. A refusal of the docker app (the app is blocked, the database is not set up, Caddy refused)
/// stands in words at the top. The owner of the centre alone; one service call (two calls to the docker app behind it, no write at a visit).
/// </summary>
// 5 trips: the owner, the settings and the links in one, the key of the docker app, and the AI app's connection (the install gives the AI only when it is there): the answer of the docker app is the page
[Budget(Trips = 5)]
[Page("/store/{app}/install", HubPermissions.Centre, MaxBody = 8192)]
public sealed class InstallPage(ProposeInstall propose, InstallApp install) : Page
{
    private ProposalView _view = null!;
    private string? _linked;          // the app that is linked at the address (the refusal of the post: the page is shown again by this same object)

    private static string AppOf(PageContext c) => c.Route("app") ?? "";

    /// <summary>The address the owner typed; null for the tile's tap (it posts <c>quick=1</c> and no address: <see cref="StoreStarter"/> finds it).</summary>
    internal static string? HostOf(FormData form) => form.Get("quick") == "1" || form.Get("nopage") == "1" ? null : form.Get("host").Trim().ToLowerInvariant();

    public override async ValueTask Load(PageContext c)
    {
        var result = await c.Run(propose, new ProposeInput(AppOf(c)));
        if (!result.Ok) { c.Fail(result.Error!); return; }
        _view = result.Value;
    }

    public override async ValueTask<PageResult> Post(PageContext c, FormData form)
    {
        var result = await c.Run(install, new InstallInput(AppOf(c), HostOf(form), form.Get("reach"), form.Get("protected") == "1", form.Get("replace_link") == "1", form.Get("nopage") == "1"));
        if (!result.Ok && result.Error!.Fields?.ContainsKey("replace_link") == true) _linked = result.Error.Message;
        return result.Ok ? PageResult.Redirect("/store/installs/" + result.Value.ToString("D")) : PageResult.Again(result.Error!);
    }

    public override void Define(PageBody page)
    {
        var v = _view;
        if (!v.Open)
        {
            // the docker app cannot be asked: the name is the id, the page says why and still shows what was done here
            page.Title("store.install_title").Action(new LinkButton("/store", "approvals.back", ButtonKind.Outline) { IconName = Ic.Left });
            page.Add(new Card(null, new BlockTitle(new Text(v.Label)), new Muted(new Text(v.App))));
            page.Add(new Notice("warn", new T(StoreRules.ProblemKey(v.Problem!))));
            if (History(v) is { } past) page.Add(past);
            return;
        }
        // the title is the app's name, never its id (decision 142); the banner carries the way back (decision 149)
        if (StoreLook.Pictured(v.App, v.Shots, v.HasIcon)) page.TitleOf(v.Label).Back("/store").HeadInBar();
        else page.TitleOf(v.Label).Action(new LinkButton("/store", "approvals.back", ButtonKind.Outline) { IconName = Ic.Left });          // a banner without a picture has no way back of its own
        page.Add(new Banner(v));
        if (Form.Problem is not null) page.Add(new ProblemNotice(Form.Problem));          // a start that was refused: said under the banner, where the press was, not only at the form further down
        if (v.History is [{ State: "running" } running, ..])
        {
            page.Add(InstallJob.Region(running));
            page.Add(new El(Tag.Div, new LinkButton("/store/installs/" + running.Id.ToString("D"), "store.progress", ButtonKind.Outline) { IconName = Ic.Clock }).Class("cluster"));
        }
        if (v.Foreign && !v.Installed) page.Add(new Notice("info", new T("store.foreign_text")));          // an app of another platform: said before anything else the page offers (decision 129)
        if (v.DockerAccess) page.Add(new Notice("warn", new T("store.docker_access_text")));          // only when the docker app says the app mounts the Docker socket

        List<IComponent> main = [], side = [];
        if (v.Shots is { Count: > 0 }) main.Add(new Pictures(v));
        if (v.About is { Description: not null } or { Features: not null }) main.Add(new AboutCard(v.About));
        if (v.About?.Notes is { } notes) main.Add(new WhatsNew(v, notes));
        if (!v.Installed) Start(v, main);
        if (GoodToKnow(v) is { } facts) side.Add(facts);
        if (v.Installed) Manage(v, side);
        if (History(v) is { } history) side.Add(history);
        if (main.Count == 0) { foreach (var part in side) page.Add(part); return; }
        page.Add(new MainSide([.. main], [.. side]));
    }

    /// <summary>The install of an app that is not here: what stands in the way, the rights it will get and the confirm card. The rights first, then the form: what the app gets is read before the button is pressed (decision 117).</summary>
    private void Start(ProposalView v, List<IComponent> main)
    {
        if (v.Blocked is not null) { main.Add(new Notice("danger", new T("store.blocked_text"))); return; }
        if (v.Leftover) main.Add(new Notice("info", new T("store.leftover_text")));
        if (v.Problem is { } problem) main.Add(new Notice("warn", new T(StoreRules.ProblemKey(problem))));
        if (v.Database && !v.DatabaseConfigured) main.Add(new Notice("warn", new T("store.database_off")));
        if (v.ExceptionCount > 0) main.Add(new Notice("info", new Say("store.exceptions", ("count", v.ExceptionCount.ToString(System.Globalization.CultureInfo.InvariantCulture)))));
        // no web page: no address, reach or protection, one button (decision 141)
        if (v.NoPage) { main.Add(new Notice("info", new T("store.no_page_text"))); main.Add(StoreConfirm.NoPageCard(v, Form)); return; }
        if (!v.Foreign) main.Add(StoreConfirm.Rights(v.Rights ?? [], id: "install"));          // a foreign app gets no right of the family: the docker app registers its sign-in client itself (decision 129)
        main.Add(StoreConfirm.Card(v, Form, _linked, connect: false, anchor: v.Foreign ? "install" : null));          // "install" is where the banner's Install leads
    }

    /// <summary>What can be done with an app that is here: Connect while no link names a family app, Update when the store has a newer version, Grant, Repair and Uninstall (one tap each, not for a system app), and apart from them "Uninstall and delete data" (decision 142).</summary>
    private static void Manage(ProposalView v, List<IComponent> side)
    {
        var connectable = !v.Linked && !v.Foreign && StoreRules.Connectable(v.App);          // a foreign app has no family link to make (decision 142)
        List<IComponent> buttons = [];
        if (connectable) buttons.Add(new LinkButton($"/store/{v.App}/connect", "store.connect_app", ButtonKind.Primary) { IconName = Ic.Link });
        if (StoreShelves.UpdateReady(v.Installed, v.System, v.Blocked, v.About?.RunningVersion, v.Version)) buttons.Add(new PostButton($"/store/{v.App}/reinstall", "store.update") { Kind = ButtonKind.Primary, IconName = "upload", Mini = false, Confirms = Reinstall.Purpose });
        buttons.AddRange(StorePage.Care(v.App, v.System, mini: false));
        List<IComponent> card = [new Muted(new T(v.System ? "store.installed_system_text" : connectable ? "store.installed_unlinked_text" : "store.installed_text"))];
        if (buttons.Count > 0) card.Add(new El(Tag.Div, [.. buttons]).Class("cluster"));
        if (v.Grant is { Count: > 0 } grant)
        {
            card.Add(new GrantLine(grant));
            card.Add(new El(Tag.Div, new PostButton("/store/" + v.App + "/grant", "store.grant") { Kind = ButtonKind.Outline, IconName = Ic.Key }).Class("cluster"));
        }
        side.Add(new Card("store.manage", [.. card]) { Id = "manage" });
        // "Uninstall and delete data": a different choice, a card of its own with its own question (not for a system app, never in the list)
        if (!v.System) side.Add(new Card("store.delete_data", new Muted(new T("store.delete_data_hint")), new El(Tag.Div, new LinkButton($"/store/{v.App}/uninstall-data", "store.uninstall_data", ButtonKind.Outline) { IconName = Ic.Trash, Dialog = true }).Class("cluster")));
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

    /// <summary>The facts that are known, each left out when it is not; null when there is none.</summary>
    private static Card? GoodToKnow(ProposalView v)
    {
        List<(string, IComponent)> facts = [];
        var about = v.About;
        var last = v.History?.FirstOrDefault(r => r.State == "done" && r.Kind is "install" or "connect");
        if (v.Installed && v.OpenAt is { } at) facts.Add(("store.host", new Text(at)));
        if (v.Installed && last?.Reach is { } reach) facts.Add(("store.reach", new T(reach == StoreRules.Internet ? "store.reach.internet" : "store.reach.home")));
        if (v.Installed && about?.RunningVersion is { } running) facts.Add(("store.fact.running", new Text(running)));
        if (v.Version is { } version) facts.Add(("store.fact.version", new Text(version)));
        if (about?.UpdatedAt is { } updated) facts.Add(("store.fact.updated", Day(updated)));
        if (about?.AddedAt is { } added) facts.Add(("store.fact.added", Day(added)));
        if (v.Category is { } category) facts.Add(("store.category", new Text(category)));
        if (about?.Source is { } source) facts.Add(("store.fact.source", new Text(source)));
        if (v.Homepage is { } homepage) facts.Add(("store.homepage", new LinkButton(homepage, "store.homepage_open", ButtonKind.Outline) { IconName = Ic.External, NewTab = true, Mini = true }));
        if (!v.Foreign) facts.Add(("store.fact.signin", new T("store.fact.signin_own")));
        if (v.Database) facts.Add(("store.fact.database", new T("store.fact.database_yes")));
        return facts.Count == 0 ? null : new Card("store.facts", new Facts([.. facts]));
    }

    private static IComponent Day(DateTimeOffset day) => new Markup((ref Html h) => h.ShortDate(DateOnly.FromDateTime(day.UtcDateTime)));

    private static Card? History(ProposalView v) => v.History is { Count: > 0 } rows
        ? new Card("store.history", new Table<InstallRow>(rows, StorePage.Recent, "store.recent_empty") { LabelKey = "store.recent" }) : null;

    /// <summary>The banner: the app, its state and the one way on (Open, Install, Connect), "What is new" when there are notes, and the way back.</summary>
    private sealed class Banner(ProposalView v) : IComponent
    {
        public void Write(ref Html h)
        {
            var language = h.Texts.Language;
            List<MediaTag> tags = [];
            if (v.Category is { } category) tags.Add(new MediaTag(category));
            if ((v.Installed ? v.About?.RunningVersion ?? v.Version : v.Version) is { } version) tags.Add(new MediaTag("Version " + version));
            tags.Add(!v.Installed ? new MediaTag(h.Plain("store.state.not_installed"), Dot: MediaDot.Quiet)
                : StoreShelves.UpdateReady(v.Installed, v.System, v.Blocked, v.About?.RunningVersion, v.Version) ? new MediaTag(h.Plain("store.state.update"), IconName: "upload")
                : new MediaTag(h.Plain("store.state.installed"), Dot: MediaDot.Ok));
            var update = StoreShelves.UpdateReady(v.Installed, v.System, v.Blocked, v.About?.RunningVersion, v.Version);
            var open = v.OpenAt is { } there ? new LinkButton(there, "store.open", ButtonKind.Neutral) { IconName = Ic.External, NewTab = true } : null;
            var primary = update ? new LinkButton("#manage", "store.update", ButtonKind.Primary) { IconName = "upload" }          // the card below holds the key that starts it
                : v.Installed
                ? v.OpenAt is { } at ? new LinkButton(at, "store.open", ButtonKind.Primary) { IconName = Ic.External, NewTab = true }
                    : !v.Linked && !v.Foreign && StoreRules.Connectable(v.App) ? new LinkButton($"/store/{v.App}/connect", "store.connect_app", ButtonKind.Primary) { IconName = Ic.Link } : null
                : v.Blocked is null ? new LinkButton("#install", "store.install", ButtonKind.Primary) { IconName = "download" } : null;
            var secondary = update && open is not null ? open : v.About?.Notes is null ? null : new LinkButton("#notes", "store.whats_new", ButtonKind.Neutral) { IconName = Ic.Info };
            StoreLook.Hero(v.App, v.Label, v.Summary?.For(language) ?? "", v.Shots, v.Category, v.HasIcon, primary, secondary, [.. tags], back: "/store").Write(ref h);
        }
    }

    /// <summary>The pictures, large and side by side; a caption is the picture's name, written as text.</summary>
    private sealed class Pictures(ProposalView v) : IComponent
    {
        public void Write(ref Html h)
        {
            var nameless = h.Plain("store.picture");
            new AppGallery([.. v.Shots!.Select((s, i) => (StoreRules.MediaPath(v.App, s.N), s.Caption ?? nameless.Replace("{name}", v.Label, StringComparison.Ordinal).Replace("{n}", (i + 1).ToString(System.Globalization.CultureInfo.InvariantCulture), StringComparison.Ordinal)))]).Write(ref h);
        }
    }

    /// <summary>The description and what the app can, in the language of the page; words of the data, written as text.</summary>
    private sealed class AboutCard(AppAbout about) : IComponent
    {
        public void Write(ref Html h)
        {
            var language = h.Texts.Language;
            List<IComponent> parts = [];
            if (about.Description?.For(language) is { } description) parts.AddRange(description.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).Select(x => (IComponent)new El(Tag.P, new Text(x))));
            if (about.Features is { } features) parts.Add(new RowList(features.Select(f => (IComponent)new ListRow(new Lead(Ic.Check), new Text(f.For(language) ?? ""), null))));
            new Card("store.about", [.. parts]).Write(ref h);
        }
    }

    /// <summary>The release notes of the version the store has, one line each.</summary>
    private sealed class WhatsNew(ProposalView v, AppSummary notes) : IComponent
    {
        public void Write(ref Html h)
        {
            var title = v.Version is { } version ? h.Plain("store.whats_new_in").Replace("{version}", version, StringComparison.Ordinal) : h.Plain("store.whats_new");
            UpdateNoteLine[] lines = [.. (notes.For(h.Texts.Language) ?? "").Split('\n', StringSplitOptions.RemoveEmptyEntries).Select(x => x.Trim().TrimStart('-', '*', '\u2022').Trim()).Where(x => x.Length > 0).Select(x => new UpdateNoteLine(UpdateNoteKind.Plain, x, null))];
            new UpdateNotes(title, lines).Write(ref h);
        }
    }
}

/// <summary>
/// The page of a connect (decision 117, docs/STORE-LINK.md): an app that runs but has no link is linked in place. It reads like the page of an install: the address the app is reached at (proposed: the one it has), how it is reached, the rights it will get in plain words, the strong ones
/// marked, and one button. The post asks the owner to confirm who they are (AUTH-15), makes the install code, asks the docker app to link and restart the app (data and version stay) and leads on to the page of the job. An app that is not installed, one that is linked already and
/// JulOS, the docker app and Caddy get a note instead of a form. The owner of the centre alone; the same budget as the install page.
/// </summary>
[Budget(Trips = 5)]
[Page("/store/{app}/connect", HubPermissions.Centre, MaxBody = 8192)]
public sealed class ConnectPage(ProposeInstall propose, ConnectApp connect) : Page
{
    private ProposalView _view = null!;
    private string? _linked;

    private static string AppOf(PageContext c) => c.Route("app") ?? "";

    public override async ValueTask Load(PageContext c)
    {
        var result = await c.Run(propose, new ProposeInput(AppOf(c), Connect: true));
        if (!result.Ok) { c.Fail(result.Error!); return; }
        _view = result.Value;
    }

    public override async ValueTask<PageResult> Post(PageContext c, FormData form)
    {
        var result = await c.Run(connect, new InstallInput(AppOf(c), InstallPage.HostOf(form), form.Get("reach"), form.Get("protected") == "1", form.Get("replace_link") == "1"));
        if (!result.Ok && result.Error!.Fields?.ContainsKey("replace_link") == true) _linked = result.Error.Message;
        return result.Ok ? PageResult.Redirect("/store/installs/" + result.Value.ToString("D")) : PageResult.Again(result.Error!);
    }

    public override void Define(PageBody page)
    {
        var v = _view;
        page.Title("store.connect_title").Sub("store.connect_sub").Action(new LinkButton("/store", "approvals.back", ButtonKind.Outline) { IconName = Ic.Left });
        page.Add(new Card(null, new BlockTitle(new Text(v.Label)), new Muted(new Text(v.App))));
        if (!v.Open) { page.Add(new Notice("warn", new T(StoreRules.ProblemKey(v.Problem!)))); return; }
        if (!StoreRules.Connectable(v.App)) { page.Add(new Notice("info", new T("store.not_connectable_text"))); return; }
        if (!v.Installed) { page.Add(new Notice("info", new T("store.not_installed_text"))); page.Add(new El(Tag.Div, new LinkButton($"/store/{v.App}/install", "store.install", ButtonKind.Primary) { IconName = Ic.Plus }).Class("cluster")); return; }
        // linked already: the notice, and below it the form to move the link to another address (the field starts empty; the same address or none stays "linked already")
        if (v.Linked) { page.Add(new Notice("ok", new T("store.linked_text"))); page.Add(StoreConfirm.Card(v, Form, _linked, connect: true, moveLink: true)); return; }
        page.Add(new Notice("info", new T("store.connect_text")));
        if (v.Problem is { } problem) page.Add(new Notice("warn", new T(StoreRules.ProblemKey(problem))));
        page.Add(StoreConfirm.Rights(v.Rights ?? []));
        page.Add(StoreConfirm.Card(v, Form, _linked, connect: true));
    }
}

/// <summary>
/// The owner's one tap on "Grant" at a tile (decision 119): the strong rights the app declares and its live link does not hold yet are added to the link (<see cref="GrantRights"/>). The tile's form posts here and the page goes back to the store; a GET says what the tap does and has the same button, for an app with no tile (the docker app). The owner of the centre alone.
/// </summary>
[Page("/store/{app}/grant", HubPermissions.Centre, MaxBody = 4096)]
public sealed class GrantPage(GrantRights grant) : Page
{
    private string _app = "";

    public override ValueTask Load(PageContext c)
    {
        _app = StoreRules.AppOk(c.Route("app")) ? c.Route("app")! : "";
        return ValueTask.CompletedTask;
    }

    public override async ValueTask<PageResult> Post(PageContext c, FormData form)
    {
        var result = await c.Run(grant, new AppInput(c.Route("app") ?? ""));
        return result.Ok ? PageResult.Redirect("/store") : PageResult.Again(result.Error!);
    }

    public override void Define(PageBody page)
    {
        page.Title("store.grant_title").Sub("store.grant_sub").Action(new LinkButton("/store", "approvals.back", ButtonKind.Outline) { IconName = Ic.Left });
        page.Add(new Notice("info", new T("store.grant_text")));
        // the tap itself, for an app with no tile of its own (the docker app is not in its own catalog, decision 138)
        if (_app.Length > 0) page.Add(new PostButton("/store/" + _app + "/grant", "store.grant") { IconName = Ic.Key });
    }
}

/// <summary>The question before the docker app rolls out the next version of an installed app (DIALOG-01, decision 39): the stack, the database and the volumes stay, the app stays linked. A dangerous step (AUTH-15). The owner alone.</summary>
[Page("/store/{app}/reinstall", HubPermissions.Centre, MaxBody = 4096)]
public sealed class ReinstallPage(ReadStoreApp read, Reinstall reinstall) : Page
{
    private DockerApp _view = null!;

    private static string AppOf(PageContext c) => c.Route("app") ?? "";

    public override async ValueTask Load(PageContext c)
    {
        var result = await c.Run(read, new ProposeInput(AppOf(c)));
        if (!result.Ok) { c.Fail(result.Error!); return; }
        _view = result.Value;
    }

    public override async ValueTask<PageResult> Post(PageContext c, FormData form)
    {
        var result = await c.Run(reinstall, new AppInput(AppOf(c)));
        return result.Ok ? PageResult.Redirect("/store/installs/" + result.Value.ToString("D")) : PageResult.Again(result.Error!);
    }

    public override void Define(PageBody page) =>
        page.Title("store.reinstall_title").AddDialog(new ConfirmDialog("store.reinstall_title",
            [new Muted(new El(Tag.Strong, new Text(_view.Label))), new Muted("store.reinstall_text")],
            "store.reinstall", $"/store/{_view.Id}/reinstall", "/store", danger: false, icon: Ic.Refresh, problem: Form.Problem) { Confirms = Reinstall.Purpose });
}

/// <summary>The question before an app is taken away (DIALOG-01, decision 39): its link is taken back and the docker app uninstalls it. A dangerous step (AUTH-15). The owner alone.</summary>
[Page("/store/{app}/uninstall", HubPermissions.Centre, MaxBody = 4096)]
public sealed class UninstallPage(ReadStoreApp read, UninstallApp uninstall) : Page
{
    private DockerApp _view = null!;

    private static string AppOf(PageContext c) => c.Route("app") ?? "";

    public override async ValueTask Load(PageContext c)
    {
        var result = await c.Run(read, new ProposeInput(AppOf(c)));
        if (!result.Ok) { c.Fail(result.Error!); return; }
        _view = result.Value;
    }

    public override async ValueTask<PageResult> Post(PageContext c, FormData form)
    {
        var result = await c.Run(uninstall, new AppInput(AppOf(c)));
        return result.Ok ? PageResult.Redirect("/store/installs/" + result.Value.ToString("D")) : PageResult.Again(result.Error!);
    }

    public override void Define(PageBody page) =>
        page.Title("store.uninstall_title").AddDialog(new ConfirmDialog("store.uninstall_title",
            [new Muted(new El(Tag.Strong, new Text(_view.Label))), new Muted("store.uninstall_text")],
            "store.uninstall", $"/store/{_view.Id}/uninstall", "/store", problem: Form.Problem) { Confirms = UninstallApp.Purpose });
}

/// <summary>
/// The one question before "Uninstall and delete data" (DIALOG-01, the owner's yes of 19 December): it says the data goes and that the docker app keeps a copy of the volumes for 7 days. The post sends <c>deleteData: true</c> (<see cref="UninstallAppAndData"/>), a dangerous step (AUTH-15: the button is the confirmation).
/// A system app has no such question (404). The owner alone.
/// </summary>
// 5 trips like the install page: the docker app's key and the settings are read before it answers
[Budget(Trips = 5)]
[Page("/store/{app}/uninstall-data", HubPermissions.Centre, MaxBody = 4096)]
public sealed class UninstallDataPage(ReadStoreApp read, UninstallAppAndData uninstall) : Page
{
    private DockerApp _view = null!;

    private static string AppOf(PageContext c) => c.Route("app") ?? "";

    public override async ValueTask Load(PageContext c)
    {
        var result = await c.Run(read, new ProposeInput(AppOf(c)));
        if (!result.Ok) { c.Fail(result.Error!); return; }
        if (StoreRules.IsSystem(result.Value.Id, result.Value.System)) { c.Fail(StoreErrors.SystemApp); return; }
        _view = result.Value;
    }

    public override async ValueTask<PageResult> Post(PageContext c, FormData form)
    {
        var result = await c.Run(uninstall, new AppInput(AppOf(c)));
        return result.Ok ? PageResult.Redirect("/store/installs/" + result.Value.ToString("D")) : PageResult.Again(result.Error!);
    }

    public override void Define(PageBody page) =>
        page.Title("store.uninstall_data_title").AddDialog(new ConfirmDialog("store.uninstall_data_title",
            [new Muted(new El(Tag.Strong, new Text(_view.Label))), new Muted("store.uninstall_data_text")],
            "store.uninstall_data", $"/store/{_view.Id}/uninstall-data", $"/store/{_view.Id}/install", problem: Form.Problem) { Confirms = UninstallAppAndData.Purpose });
}


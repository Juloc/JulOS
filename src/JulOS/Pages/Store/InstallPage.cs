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
        Body(page);
        if (_view.Open && StoreFacts.Gallery(_view) is { } gallery) page.Add(gallery);          // the screenshots last: they never push the buttons down
    }

    /// <summary>The first card: icon (when there is one), name and id, category and the homepage as an external link.</summary>
    private static IComponent Head(ProposalView v)
    {
        var text = new List<IComponent> { new El(Tag.H2, new Text(v.Label)).Class("card-title"), new Muted(new Text(v.App)) };
        if (v.Category is { } category) text.Add(new Muted(new Say("store.category_line", ("category", category))));
        if (v.Homepage is { } homepage) text.Add(new El(Tag.Div, new LinkButton(homepage, "store.homepage", ButtonKind.Outline) { IconName = Ic.External, NewTab = true, Mini = true }).Class("cluster"));
        if (!v.HasIcon) return new Card(null, [.. text]);
        return new Card(null, new El(Tag.Div, new Avatar(v.Label) { Image = StoreRules.MediaPath(v.App), Square = true, Size = AvatarSize.Head }, new El(Tag.Div, [.. text])).Class("cluster"));
    }

    private void Body(PageBody page)
    {
        var v = _view;
        // the title is the app's name, never its id (decision 142); when the docker app cannot be asked the name is the id, and the page says why
        (v.Open ? page.TitleOf(v.Label) : page.Title("store.install_title")).Action(new LinkButton("/store", "approvals.back", ButtonKind.Outline) { IconName = Ic.Left });
        page.Add(Head(v));
        if (v.Open && !v.Installed) page.Sub("store.install_sub");
        if (!v.Open) { page.Add(new Notice("warn", new T(StoreRules.ProblemKey(v.Problem!)))); return; }
        if (v.Foreign) page.Add(new Notice("warn", new T("store.foreign_text")));
        if (v.DockerAccess) page.Add(new Notice("warn", new T("store.docker_access_text")));          // only when the docker app says the app mounts the Docker socket          // an app of another platform: said before anything else the page offers (decision 129)
        if (v.Installed)
        {
            var connectable = !v.Linked && !v.Foreign && StoreRules.Connectable(v.App);          // a foreign app has no family link to make (decision 142)
            page.Add(new Notice("info", new T(v.System ? "store.installed_system_text" : connectable ? "store.installed_unlinked_text" : "store.installed_text")));
            var buttons = new List<IComponent>();
            if (connectable) buttons.Add(new LinkButton($"/store/{v.App}/connect", "store.connect_app", ButtonKind.Primary) { IconName = Ic.Link });
            if (v.OpenAt is { } at) buttons.Add(new LinkButton(at, "store.open", ButtonKind.Primary) { IconName = Ic.External, NewTab = true });
            // Repair and Uninstall: one tap each, as on the tile; "Uninstall and delete data" is a different choice and stands apart below (decision 142)
            buttons.AddRange(StorePage.Care(v.App, v.System, mini: false));
            if (buttons.Count > 0) page.Add(new El(Tag.Div, [.. buttons]).Class("cluster"));
            // "Uninstall and delete data": a different choice, a card of its own with its own question (not for a system app, never on a tile)
            if (!v.System) page.Add(new Card("store.delete_data", new Muted(new T("store.delete_data_hint")), new El(Tag.Div, new LinkButton($"/store/{v.App}/uninstall-data", "store.uninstall_data", ButtonKind.Outline) { IconName = Ic.Trash, Dialog = true }).Class("cluster")));
            return;
        }
        if (v.Blocked is not null) { page.Add(new Notice("danger", new T("store.blocked_text"))); return; }
        if (v.Leftover) page.Add(new Notice("info", new T("store.leftover_text")));
        if (v.Problem is { } problem) page.Add(new Notice("warn", new T(StoreRules.ProblemKey(problem))));
        if (v.Database && !v.DatabaseConfigured) page.Add(new Notice("warn", new T("store.database_off")));
        if (v.ExceptionCount > 0) page.Add(new Notice("info", new Say("store.exceptions", ("count", v.ExceptionCount.ToString(System.Globalization.CultureInfo.InvariantCulture)))));
        // the rights first, then the form: what the app gets is read before the button is pressed (decision 117); an address that is linked to an app of another way (the answer of a refused post) shows the box that allows the store to take that link back
        if (v.NoPage) { page.Add(new Notice("info", new T("store.no_page_text"))); page.Add(StoreConfirm.NoPageCard(v, Form)); return; }          // no web page: no address, reach or protection, one button (decision 141)
        if (!v.Foreign) page.Add(StoreConfirm.Rights(v.Rights ?? []));          // a foreign app gets no right of the family: the docker app registers its sign-in client itself (decision 129)
        page.Add(StoreConfirm.Card(v, Form, _linked, connect: false));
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
        page.Add(new Card(null, new El(Tag.H2, new Text(v.Label)).Class("card-title"), new Muted(new Text(v.App))));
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


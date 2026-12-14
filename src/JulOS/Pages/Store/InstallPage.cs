using Base.Service;
using Base.Ui;
using JulOS.Hub;

namespace JulOS.Store;

/// <summary>
/// The page of one app of the store, and its one click (decision 37): JulOS proposes the address (the docker app and Caddy: the app's id, a number when it is taken) and how the app is reached (the catalog's default, none is "home"); the owner may change the address and then
/// presses Install ONCE. The post asks the owner to confirm who they are (AUTH-15: the proof is used up and the post is run again after it), makes the install code, starts the job at the docker app and leads on to the page of the job. For an app that is installed already the page is its
/// own page: reinstall or uninstall. A refusal of the docker app (the app is blocked, the database is not set up, Caddy refused) stands in words at the top. The owner of the centre alone; one service call (two calls to the docker app behind it, no write at a visit).
/// </summary>
// 5 trips: the owner and the settings in one, the key of the docker app, and the AI app's connection (the install gives the AI only when it is there): the answer of the docker app is the page
[Budget(Trips = 5)]
[Page("/store/{app}/install", HubPermissions.Centre, MaxBody = 8192)]
public sealed class InstallPage(ProposeInstall propose, InstallApp install) : Page
{
    private ProposalView _view = null!;
    private string? _linked;          // the app that is linked at the address (the refusal of the post: the page is shown again by this same object)

    private static string AppOf(PageContext c) => c.Route("app") ?? "";

    public override async ValueTask Load(PageContext c)
    {
        var result = await c.Run(propose, new ProposeInput(AppOf(c)));
        if (!result.Ok) { c.Fail(result.Error!); return; }
        _view = result.Value;
    }

    public override async ValueTask<PageResult> Post(PageContext c, FormData form)
    {
        var result = await c.Run(install, new InstallInput(AppOf(c), form.Get("host")?.Trim().ToLowerInvariant(), form.Get("reach"), form.Get("protected") == "1", form.Get("replace_link") == "1"));
        if (!result.Ok && result.Error!.Fields?.ContainsKey("replace_link") == true) _linked = result.Error.Message;
        return result.Ok ? PageResult.Redirect("/store/installs/" + result.Value.ToString("D")) : PageResult.Again(result.Error!);
    }

    public override void Define(PageBody page)
    {
        var v = _view;
        page.Title("store.install_title").Sub("store.install_sub").Action(new LinkButton("/store", "approvals.back", ButtonKind.Outline) { IconName = Ic.Left });
        page.Add(new Card(null, new El(Tag.H2, new Text(v.Label)).Class("card-title"), new Muted(new Text(v.App))));
        if (!v.Open) { page.Add(new Notice("warn", new T(StoreRules.ProblemKey(v.Problem!)))); return; }
        if (v.Installed)
        {
            page.Add(new Notice("info", new T("store.installed_text")));
            if (v.System) return;
            page.Add(new El(Tag.Div, new LinkButton($"/store/{v.App}/reinstall", "store.reinstall", ButtonKind.Primary) { IconName = Ic.Refresh }, new LinkButton($"/store/{v.App}/uninstall", "store.uninstall", ButtonKind.Outline) { IconName = Ic.Trash }).Class("cluster"));
            return;
        }
        if (v.Blocked is { } blocked) { page.Add(new Notice("danger", new T("store.blocked_text"), new Text(" "), new Text(blocked))); return; }
        if (v.Problem is { } problem) page.Add(new Notice("warn", new T(StoreRules.ProblemKey(problem))));
        if (v.Database && !v.DatabaseConfigured) page.Add(new Notice("warn", new T("store.database_off")));
        if (v.ExceptionCount > 0) page.Add(new Notice("info", new Say("store.exceptions", ("count", v.ExceptionCount.ToString(System.Globalization.CultureInfo.InvariantCulture)))));
        const string id = "install-form";
        // an address that is linked to an app of another way (the answer of a refused post): the box that allows the store to take that link back
        var linked = _linked;
        page.Add(new Card("store.confirm",
            new ProblemNotice(Form.Problem),
            linked is null ? new Text("") : new Notice("warn", new Say("store.link_exists", ("name", linked))),
            new Form($"/store/{v.App}/install",
                new FormControl("host", "store.host", Form, maxLength: 253, start: v.Host).Hint(v.Problem is null ? "store.host_hint" : "store.host_hint_own").Hints("off").Raw().Required(),
                new FormSegmented("reach", "store.reach", Form, [new Choice(StoreRules.Home, "store.reach.home"), new Choice(StoreRules.Internet, "store.reach.internet")], v.Reach),
                new FormCheck("protected", "store.protected", Form, start: v.Protected),
                new Muted(new T("store.protected_hint")),
                linked is null ? new Text("") : new FormCheck("replace_link", "store.replace_link", Form)) { Id = id, Confirms = InstallApp.Purpose },
            new Muted(new T(v.AiOn ? "store.gives_ai" : "store.gives")),
            new El(Tag.Div, new Button("store.install") { FormId = id, IconName = Ic.Plus }, new LinkButton("/store", "common.cancel", ButtonKind.Quiet) { IconName = Ic.X }).Class("cluster")));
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

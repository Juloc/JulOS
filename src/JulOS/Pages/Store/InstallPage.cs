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
public sealed class InstallPage(ProposeInstall propose, InstallApp install, StoreMemory memory, TextCatalog texts) : Page
{
    private ProposalView _view = null!;
    private Guid? _job;
    private bool _queued;
    private bool _inWindow;
        private string? _linked;          // the app that is linked at the address (the refusal of the post: the page is shown again by this same object)

    private static string AppOf(PageContext c) => c.Route("app") ?? "";

    /// <summary>The address the owner typed; null for the tile's tap (it posts <c>quick=1</c> and no address: <see cref="StoreStarter"/> finds it).</summary>
    internal static string? HostOf(FormData form)
    {
        if (form.Get("quick") == "1" || form.Get("nopage") == "1") return null;
        var host = form.Get("host").Trim().ToLowerInvariant();
        return host.Length == 0 && form.Get("access").Length > 0 ? null : host;
    }

    public override async ValueTask Load(PageContext c)
    {
        var result = await c.Run(propose, new ProposeInput(AppOf(c)));
        if (!result.Ok) { c.Fail(result.Error!); return; }
        _view = result.Value.In(StoreWords.LanguageOf(texts, c));
        _queued = memory.Waiting.Contains(_view.App);
        _job = c.QueryGuid("job");
        // a window of the desk has no side list: only there the banner carries the way back (elsewhere the side list or the phone's bar has it)
        _inWindow = c.Request.Headers["Sec-Fetch-Dest"] == "iframe" && c.Request.Headers["Sec-Fetch-Site"] == "same-origin";
    }

    public override async ValueTask<PageResult> Post(PageContext c, FormData form)
    {
        var result = await c.Run(install, new InstallInput(AppOf(c), HostOf(form), form.Get("reach") is { Length: > 0 } reach ? reach : null, form.Get("protected") == "1", form.Get("replace_link") == "1", form.Get("nopage") == "1",
            form.Get("access") is { Length: > 0 } access ? access : null));
        if (StoreKeys.Stay(c, form, memory, AppOf(c), result.Ok ? null : result.Error) is { } stay) return stay;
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
            if (Job(v) is { } open) page.Add(new LiveRegion(InstallJob.RegionName, InstallCardPart.At(open.Id), InstallJob.Stream, new JobCard(open, null, v.Linked)));
            if (History(v) is { } past) page.Add(past);
            return;
        }
        // the title is the app's name, never its id (decision 142); the banner carries the way back (decision 149)
        // one way back and one "⋮" on a screen: the side list's "Back" where it shows (app.css hides the banner's there), the bar's on a phone, where the banner's "⋮" is hidden too and its lines stand in the bar's
        page.TitleOf(v.Label).Back("/store").HeadInBar().HeadMenu(Actions(v));
        page.Add(new SwapPart("banner", new Banner(v, _queued, _inWindow)));
        if (v.Installed && !v.System && !v.RenewKeeps) page.Add(new Muted(new T("store.renew_waits")));
        // what the job changes, one named part: a start posts in the background (below) and the page takes it over where it stands, without a reload
        List<IComponent> area = [];
        if (Form.Problem is not null) area.Add(new ProblemNotice(Form.Problem));          // a start that was refused: said under the banner, where the press was, not only at the form further down
        var job = Job(v);
        if (job is not null)
        {
            var answer = job.AnswerHref is { } href && href.StartsWith('/') && !href.StartsWith("//") && v.DockerOrigin is { } origin ? origin + href : null;
            area.Add(new LiveRegion(InstallJob.RegionName, InstallCardPart.At(job.Id), InstallJob.Stream, new JobCard(job, answer, v.Linked)));
        }
        page.Add(new SwapPart("jobarea", [.. area]));
        if (v.Foreign && !v.Installed) page.Add(new Notice("info", new T("store.foreign_text")));          // an app of another platform: said before anything else the page offers (decision 129)
        if (v.DockerAccess) page.Add(new Notice("warn", new T("store.docker_access_text")));          // only when the docker app says the app mounts the Docker socket
        if (v.Installed && v.System) page.Add(new Notice("info", new T("store.installed_system_text")));
        else if (v.Installed && !v.Linked && !v.Foreign && StoreRules.Connectable(v.App)) page.Add(new Notice("info", new T("store.installed_unlinked_text")));

        List<IComponent> main = [], side = [];
        if (v.Shots is { Count: > 1 }) main.Add(new Pictures(v));          // one picture is in the banner already: no half-empty well
        if (v.About is { Description: not null } or { Features: not null }) main.Add(new AboutCard(v.About));
        if (v.About?.Notes is { } notes) main.Add(new WhatsNew(v, notes));
        if (!v.Installed) Start(v, main, job is { State: "running" });
        side.Add(new SwapPart("facts", GoodToKnow(v) is { } facts ? [facts] : []));
        if (v.Installed && v.Grant is { Count: > 0 } grant)
            side.Add(new Card("store.grant_title", new GrantLine(grant), new El(Tag.Div, new PostButton("/store/" + v.App + "/grant", StoreLook.FreeKey(grant) ?? "store.grant") { Kind = ButtonKind.Outline, IconName = Ic.Key }).Class("cluster")));
        side.Add(new SwapPart("past", History(v) is { } history ? [history] : []));
        if (main.Count == 0) { foreach (var part in side) page.Add(part); }
        else page.Add(new MainSide([.. main], [.. side]));
        page.Add(StoreKeys.Count(v.History ?? []));
    }

    /// <summary>What else can be done with this app, the lines of the "⋮": connect, repair, uninstall, delete the data.</summary>
    private static MenuItem[] Actions(ProposalView v)
    {
        List<MenuItem> menu = [];
        if (v.Installed && v.OpenAt is { } at) menu.Add(StoreLook.OpenInTab(at));
        if (Connectable(v)) menu.Add(MenuItem.Link("store.connect_app", $"/store/{v.App}/connect", Ic.Link));
        if (v.Installed && !v.System)
        {
            var repair = MenuItem.Link("store.repair", $"/store/{v.App}/reinstall", Ic.Refresh, dialog: true);
            menu.Add(v.RenewKeeps ? repair : repair.Off());
            menu.Add(MenuItem.Link("store.remove", $"/store/{v.App}/uninstall", Ic.Trash, dialog: true));
            menu.Add(MenuItem.Link("store.uninstall_data", $"/store/{v.App}/uninstall-data", Ic.Trash, danger: true, dialog: true));
        }
        return [.. menu];
    }

    private static bool Connectable(ProposalView v) => v.Installed && !v.Linked && !v.Foreign && StoreRules.Connectable(v.App);          // a foreign app has no family link to make (decision 142)

    /// <summary>The job this page shows: the one the address names, when it is one of this app, else the one that runs now, else an install or update that has just ended (its steps stay where they ran, <see cref="KeyFacts.JustDone"/>).</summary>
    private InstallRow? Job(ProposalView v) => v.History?.FirstOrDefault(r => r.Id == _job) ?? v.History?.FirstOrDefault(r => r.State == "running")
        ?? v.History?.Take(1).FirstOrDefault(r => r.Kind is "install" or "reinstall" && r.FinishedAt is { } at && memory.Now - at < KeyFacts.Fresh);

    /// <summary>The install of an app that is not here: what stands in the way, the rights it will get and the one question. The rights first, then the form: what the app gets is read before the button is pressed (decision 117).</summary>
    private void Start(ProposalView v, List<IComponent> main, bool running)
    {
        if (v.Blocked is not null) { main.Add(new Notice("danger", new T("store.blocked_text"))); return; }
        if (v.Leftover) main.Add(new Notice("info", new T("store.leftover_text")));
        if (v.Problem is { } problem) main.Add(new Notice("warn", new T(StoreRules.ProblemKey(problem))));
        if (v.Database && !v.DatabaseConfigured) main.Add(new Notice("warn", new T("store.database_off")));
        if (v.ExceptionCount > 0) main.Add(new Notice("info", new Say("store.exceptions", ("count", v.ExceptionCount.ToString(System.Globalization.CultureInfo.InvariantCulture)))));
        // no web page: no address and no question of who reaches it, one button (decision 141)
        // the form posts in the background and names what it changes; while the job runs the part is empty, there is nothing to start
        if (v.NoPage) { main.Add(new Notice("info", new T("store.no_page_text"))); main.Add(new SwapPart("start", running ? [] : [StoreConfirm.NoPageCard(v, Form)])); return; }
        main.Add(new SwapPart("start", running ? [] : [StoreConfirm.Card(v, Form, _linked, connect: false, anchor: "install")]));          // "install" is where the banner's Install leads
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
        if (v.Installed && last?.Reach is { } reach) facts.Add(("store.reach", new T(reach != StoreRules.Internet ? "store.access.home" : last.Protected ? "store.access.protected" : "store.access.open")));
        if (v.Installed && about?.RunningVersion is { } running) facts.Add(("store.fact.running", new Text(running)));
        if (v.Version is { } version) facts.Add(("store.fact.version", new Text(version)));
        if (about?.UpdatedAt is { } updated) facts.Add(("store.fact.updated", Day(updated)));
        if (about?.AddedAt is { } added) facts.Add(("store.fact.added", Day(added)));
        if (v.Category is { } category) facts.Add(("store.category", new CategoryText(category)));
        if (about?.Source is { } source) facts.Add(("store.fact.source", new Text(source)));
        if (v.Homepage is { } homepage) facts.Add(("store.homepage", new LinkButton(homepage, "store.homepage_open", ButtonKind.Outline) { IconName = Ic.External, NewTab = true, Mini = true }));
        if (!v.Foreign) facts.Add(("store.fact.signin", new T("store.fact.signin_own")));
        if (v.Database) facts.Add(("store.fact.database", new T("store.fact.database_yes")));
        return facts.Count == 0 ? null : new Card("store.facts", new Facts([.. facts]));
    }

    private static IComponent Day(DateTimeOffset day) => new Markup((ref Html h) => h.ShortDate(DateOnly.FromDateTime(day.UtcDateTime)));

    private static Card? History(ProposalView v) => v.History is { Count: > 0 } rows
        ? new Card("store.history", new StoreHistory(rows, app => StoreLook.Picture(app, v.HasIcon))) { Id = "history" } : null;

    /// <summary>The banner: the app, its state, the one way on (Update, Open, Install, Connect), "What is new" when there are notes, the way back and the "⋮" with what else can be done (repair, uninstall, delete the data).</summary>
    private sealed class Banner(ProposalView v, bool queued, bool inWindow) : IComponent
    {
        public void Write(ref Html h)
        {
            var language = h.Texts.Language;
            List<MediaTag> tags = [];
            if (v.Category is { } category) tags.Add(new MediaTag(StoreCategories.TextKey(category) is { } word ? System.Net.WebUtility.HtmlDecode(h.Plain(word)) : category));
            if ((v.Installed ? v.About?.RunningVersion ?? v.Version : v.Version) is { } version) tags.Add(new MediaTag("Version " + version));
            var update = StoreShelves.UpdateReady(v.Installed, v.System, v.Blocked, v.About?.RunningVersion, v.Version);
            if (update) tags.Add(new MediaTag(h.Plain("store.state.update"), IconName: Ic.Refresh));
            else if (v.Installed) tags.Add(new MediaTag(h.Plain("store.state.installed"), IconName: Ic.Check));
            var connectable = Connectable(v);
            var open = v.Installed && v.OpenAt is { } there ? new LinkButton(there, "store.open", ButtonKind.Neutral) { IconName = Ic.Window, NewTab = true, InDesk = true } : null;
            var busy = v.History is [{ State: "running" }, ..];          // while a job runs the banner offers no way to start another one
            var running = v.History?.FirstOrDefault(r => r.State == "running");
            // the key that shows the job in itself: while a job runs or waits, and for an update (the key asks first, in a dialog)
            var facts = new KeyFacts(v.App, v.Installed, v.Blocked is not null, false, update, v.RenewKeeps, v.OpenAt, running, queued, running ?? v.History?.FirstOrDefault(), null);
            var key = facts.Busy || update ? StoreKeys.Key(facts, KeyPlace.Banner, []) : null;
            var primary = busy || key is not null ? null
                : v.Installed ? (v.OpenAt is { } at ? new LinkButton(at, "store.open", ButtonKind.Primary) { IconName = Ic.Window, NewTab = true, InDesk = true }
                    : connectable ? new LinkButton($"/store/{v.App}/connect", "store.connect_app", ButtonKind.Primary) { IconName = Ic.Link } : null)
                : v.Blocked is null ? new LinkButton("#install", "store.install", ButtonKind.Primary) { IconName = "download" } : null;
            var secondary = update && open is not null ? open : v.About?.Notes is null ? null : new LinkButton("#notes", "store.whats_new", ButtonKind.Neutral) { IconName = Ic.Info };
            StoreLook.Hero(v.App, v.Label, v.Summary?.For(language) ?? "", v.Shots, v.Category, v.HasIcon, primary, secondary, [.. tags], back: inWindow ? "/store" : null, menu: Actions(v), menuWideOnly: true, key: key).Write(ref h);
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

    /// <summary>The description as text, in the language of the page; what the app can, when the docker app names it, follows as a sentence of its own. Words of the data, written as text.</summary>
    private sealed class AboutCard(AppAbout about) : IComponent
    {
        public void Write(ref Html h)
        {
            var language = h.Texts.Language;
            List<string> paragraphs = [.. about.Description?.For(language)?.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries) ?? []];
            if (about.Features is { } features)
                paragraphs.Add(string.Join(' ', features.Select(f => f.For(language)).OfType<string>().Select(x => x.TrimEnd('.', ' ') + ".")));
            new Card("store.about", [.. paragraphs.Select(x => (IComponent)new El(Tag.P, new Text(x)))]).Write(ref h);
        }
    }

    /// <summary>The release notes of the version the store has, one line each.</summary>
    private sealed class WhatsNew(ProposalView v, AppSummary notes) : IComponent
    {
        public void Write(ref Html h)
        {
            var title = v.Version is { } version ? h.Plain("store.whats_new_in").Replace("{version}", version, StringComparison.Ordinal) : h.Plain("store.whats_new");
            new UpdateNotes(title, StoreLook.Notes(notes.For(h.Texts.Language) ?? "")).Write(ref h);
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
public sealed class ConnectPage(ProposeInstall propose, ConnectApp connect, TextCatalog texts) : Page
{
    private ProposalView _view = null!;
    private string? _linked;

    private static string AppOf(PageContext c) => c.Route("app") ?? "";

    public override async ValueTask Load(PageContext c)
    {
        var result = await c.Run(propose, new ProposeInput(AppOf(c), Connect: true));
        if (!result.Ok) { c.Fail(result.Error!); return; }
        _view = result.Value.In(StoreWords.LanguageOf(texts, c));
    }

    public override async ValueTask<PageResult> Post(PageContext c, FormData form)
    {
        var result = await c.Run(connect, new InstallInput(AppOf(c), InstallPage.HostOf(form), form.Get("quick") == "1" ? null : form.Get("reach"), form.Get("protected") == "1", form.Get("replace_link") == "1"));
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
        page.Add(StoreConfirm.Card(v, Form, _linked, connect: true));
    }
}

/// <summary>
/// The owner's one tap on "Grant" at a tile (decision 119): the strong rights the app declares and its live link does not hold yet are added to the link (<see cref="GrantRights"/>). The tile's form posts here and the page goes back to the store; a GET says what the tap does and has the same button, for an app with no tile (the docker app).
/// The tap never ends silently: with nothing to grant the page says so and offers to load the store list again (the docker app's page of its sources), since an old list is the usual reason. The owner of the centre alone.
/// </summary>
[Page("/store/{app}/grant", HubPermissions.Centre, MaxBody = 4096)]
public sealed class GrantPage(GrantRights grant, ReadStoreSettings settings, TextCatalog texts) : Page
{
    private string _app = "";
    private string? _nothing;          // the app's name when the tap found nothing to give
    private string? _docker;

    public override ValueTask Load(PageContext c)
    {
        _app = StoreRules.AppOk(c.Route("app")) ? c.Route("app")! : "";
        return ValueTask.CompletedTask;
    }

    public override async ValueTask<PageResult> Post(PageContext c, FormData form)
    {
        var result = await c.Run(grant, new GrantInput(c.Route("app") ?? ""));
        if (!result.Ok) return PageResult.Again(result.Error!);
        if (result.Value.Added.Length > 0) return PageResult.Redirect(form.Get("back") == "installed" ? "/store/installed" : "/store", "store.granted");
        _nothing = StoreWords.Name(result.Value.Labels, StoreWords.LanguageOf(texts, c)) ?? result.Value.Label;
        var read = await c.Run(settings, default);
        if (read.Ok) _docker = read.Value.DockerOrigin;
        return PageResult.Render();
    }

    public override void Define(PageBody page)
    {
        page.Title("store.grant_title").Sub("store.grant_sub").Action(new LinkButton("/store", "approvals.back", ButtonKind.Outline) { IconName = Ic.Left });
        if (_nothing is { } name)
        {
            List<IComponent> parts = [new Notice("info", new Say("store.grant_nothing", ("name", name)))];
            if (_docker is { } docker)
                parts.Add(new El(Tag.Div, new LinkButton(docker + "/install/sources", "store.list_reload", ButtonKind.Primary) { IconName = Ic.Refresh, NewTab = true, InDesk = true },
                    new PostButton("/store/" + _app + "/grant", "store.grant_again") { IconName = Ic.Key, Kind = ButtonKind.Outline }).Class("cluster"));
            page.Add(new Card(null, new El(Tag.Div, [.. parts]).Class("stack")));
            return;
        }
        page.Add(new Notice("info", new T("store.grant_text")));
        // the tap itself, for an app with no tile of its own (the docker app is not in its own catalog, decision 138)
        if (_app.Length > 0) page.Add(new PostButton("/store/" + _app + "/grant", "store.grant") { IconName = Ic.Key });
    }
}

/// <summary>The question before the docker app rolls out the next version of an installed app (DIALOG-01, decision 39): the stack, the database and the volumes stay, the app stays linked. A dangerous step (AUTH-15). The owner alone.</summary>
[Page("/store/{app}/reinstall", HubPermissions.Centre, MaxBody = 4096)]
public sealed class ReinstallPage(ReadStoreApp read, Reinstall reinstall, StoreMemory memory, TextCatalog texts) : Page
{
    private DockerApp _view = null!;
    private bool _update;

    private static string AppOf(PageContext c) => c.Route("app") ?? "";

    public override async ValueTask Load(PageContext c)
    {
        _update = c.Query("as") == "update";
        var result = await c.Run(read, new ProposeInput(AppOf(c)));
        if (!result.Ok) { c.Fail(result.Error!); return; }
        _view = result.Value.In(StoreWords.LanguageOf(texts, c));
    }

    public override async ValueTask<PageResult> Post(PageContext c, FormData form)
    {
        var result = await c.Run(reinstall, new AppInput(AppOf(c)));
        if (StoreKeys.Stay(c, form, memory, AppOf(c), result.Ok ? null : result.Error) is { } stay) return stay;
        if (!result.Ok) return PageResult.Again(result.Error!);
        return PageResult.Redirect(form.Get("back") == "installed" ? "/store/installed" : "/store/installs/" + result.Value.ToString("D"));
    }

    public override void Define(PageBody page)
    {
        var title = _update ? "store.update_title" : "store.reinstall_title";
        page.Title(title).AddDialog(new ConfirmDialog(title,
            [new Muted(new El(Tag.Strong, new Text(_view.Label))), new Muted(_update ? "store.update_text" : "store.reinstall_text")],
            _update ? "store.update" : "store.repair", $"/store/{_view.Id}/reinstall", $"/store/{_view.Id}/install", danger: false, icon: Ic.Refresh, problem: Form.Problem) { Confirms = Reinstall.Purpose });
    }
}

/// <summary>The question before an app is taken away (DIALOG-01, decision 39): its link is taken back and the docker app uninstalls it. A dangerous step (AUTH-15). The owner alone.</summary>
[Page("/store/{app}/uninstall", HubPermissions.Centre, MaxBody = 4096)]
public sealed class UninstallPage(ReadStoreApp read, UninstallApp uninstall, TextCatalog texts) : Page
{
    private DockerApp _view = null!;

    private static string AppOf(PageContext c) => c.Route("app") ?? "";

    public override async ValueTask Load(PageContext c)
    {
        var result = await c.Run(read, new ProposeInput(AppOf(c)));
        if (!result.Ok) { c.Fail(result.Error!); return; }
        _view = result.Value.In(StoreWords.LanguageOf(texts, c));
    }

    public override async ValueTask<PageResult> Post(PageContext c, FormData form)
    {
        var result = await c.Run(uninstall, new AppInput(AppOf(c)));
        return result.Ok ? PageResult.Redirect("/store/installs/" + result.Value.ToString("D")) : PageResult.Again(result.Error!);
    }

    public override void Define(PageBody page) =>
        page.Title("store.uninstall_title").AddDialog(new ConfirmDialog("store.uninstall_title",
            [new Muted(new El(Tag.Strong, new Text(_view.Label))), new Muted("store.uninstall_text")],
            "store.remove", $"/store/{_view.Id}/uninstall", "/store", problem: Form.Problem) { Confirms = UninstallApp.Purpose });
}

/// <summary>
/// The one question before "Uninstall and delete data" (DIALOG-01, the owner's yes of 19 December): it says the data goes and that the docker app keeps a copy of the volumes for 7 days. The post sends <c>deleteData: true</c> (<see cref="UninstallAppAndData"/>), a dangerous step (AUTH-15: the button is the confirmation).
/// A system app has no such question (404). The owner alone.
/// </summary>
// 5 trips like the install page: the docker app's key and the settings are read before it answers
[Budget(Trips = 5)]
[Page("/store/{app}/uninstall-data", HubPermissions.Centre, MaxBody = 4096)]
public sealed class UninstallDataPage(ReadStoreApp read, UninstallAppAndData uninstall, TextCatalog texts) : Page
{
    private DockerApp _view = null!;

    private static string AppOf(PageContext c) => c.Route("app") ?? "";

    public override async ValueTask Load(PageContext c)
    {
        var result = await c.Run(read, new ProposeInput(AppOf(c)));
        if (!result.Ok) { c.Fail(result.Error!); return; }
        if (StoreRules.IsSystem(result.Value.Id, result.Value.System)) { c.Fail(StoreErrors.SystemApp); return; }
        _view = result.Value.In(StoreWords.LanguageOf(texts, c));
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

/// <summary>The card of one job alone, asked by the live region of the app's page when the store's stream says a job moved: the same card as the page. The owner of the centre alone, the same read as the progress page.</summary>
[Part("/store/installs/{id:guid}/card", HubPermissions.Centre)]
public sealed class InstallCardPart(ReadInstall read, TextCatalog texts, JulOS.Desktop.DeskMemory desk) : Part
{
    private InstallDetail _view = null!;

    internal static string At(Guid id) => "/store/installs/" + id.ToString("D") + "/card";

    public override string? TitleKey => "store.job_title";

    public override async ValueTask Load(PageContext c)
    {
        var result = await c.Run(read, c.RouteGuid("id") ?? Guid.Empty);
        if (!result.Ok) { c.Fail(result.Error!); return; }
        _view = result.Value with { Row = result.Value.Row.In(StoreWords.LanguageOf(texts, c), desk.NamesOf(result.Value.Row.App)) };
    }

    public override IComponent Define() => new JobCard(_view.Row, _view.AnswerUrl, _view.Linked);
}

/// <summary>
/// The job on the app's own page (decision 150): while it runs its steps (the base's timeline, written again by the live region around it when the store's stream says the job moved, so the page never reloads), the way to a question of the docker app, and at its end how it ended with what it left: the address,
/// the link, the rights given and the warnings.
/// </summary>
internal sealed class JobCard(InstallRow row, string? answer, bool linked) : IComponent
{
    public void Write(ref Html h)
    {
        var (key, values) = StoreTimeline.Outcome(row);
        var line = values.Aggregate(h.Plain(key), (text, x) => text.Replace("{" + x.Item1 + "}", x.Item2, StringComparison.Ordinal));
        if (row is { State: "failed", Why: { } why }) line = why;          // the docker app's reason, written as text like the sentence
        var words = h.Texts;
        string Word(string k) => System.Net.WebUtility.HtmlDecode(System.Text.Encoding.UTF8.GetString(words.Get(k)));
        var title = h.Plain("store.job_sub." + row.Kind).Replace("{app}", row.Label, StringComparison.Ordinal);
        List<IComponent> parts = [];
        if (row.State == "running" && answer is not null) parts.Add(new Notice("warn", new T("store.asks." + (row.Question == "address" ? "address" : "exceptions")), new Text(" "), new LinkButton(answer, "store.answer", ButtonKind.Primary) { IconName = Ic.External, NewTab = true, InDesk = true }));
        if (row.State != "running") parts.Add(new Notice(row.State == "failed" ? "danger" : row.Outcome == "data_left" ? "warn" : "ok", new Text(line)));
        if (row is { State: "failed", Outcome: "own_changes", Kept: { Count: > 0 } changes }) parts.AddRange(changes.Select(line => (IComponent)new El(Tag.P, new Text(line))));
        // a failure is said once, in the notice on top: the foot of the steps (the base always draws it, two lines high) says the one word
        if (row.State != "failed" || row.Steps.Count > 0) parts.Add(new StepTimeline(StoreTimeline.View(row, Word, row.State == "failed" ? h.Plain("store.job.failed") : line), "/store/installs/" + row.Id.ToString("D") + "/timeline") { Live = false });          // never its own poll: at the end it would read the page again
        List<(string, IComponent)> facts = [];
        if (row.Host is { } host) facts.Add(("store.host", new Text(host)));
        if (row.Address is { } address)
        {
            facts.Add(("store.address", new Text(address)));
            if (StoreRules.AddressWord(row.AddressState) is { } state) facts.Add(("store.address_state", new T("store.addrstate." + state)));          // a known state in our words, any other left out
        }
        if (row.Kind is "install" or "connect" && row.State == "done") facts.Add(("store.link", new T(linked ? "store.link.live" : "store.link.waiting")));
        if (facts.Count > 0) parts.Add(new Facts([.. facts]));
        if (row.Warnings.Count > 0) parts.Add(new El(Tag.P, new Say("store.warnings_count", ("count", row.Warnings.Count.ToString(System.Globalization.CultureInfo.InvariantCulture)))));          // the words are the docker app's own: read there (I18N-01)
        new Card(null, [new BlockTitle(new Text(title)), .. parts]) { Id = "job" }.Write(ref h);
        if (row.Rights is { Count: > 0 } rights) new Card("store.rights_given", StoreConfirm.Rights(rights)).Write(ref h);
    }
}

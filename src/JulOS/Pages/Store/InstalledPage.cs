using Base.Service;
using Base.Ui;
using JulOS.Hub;

namespace JulOS.Store;

/// <summary>
/// The installed apps (decision 150): one plain list, updates first, built from the base's update parts. An update runs in its row with its steps; "Update all" rolls them out one after another; every row opens its app's page, has Open and a "⋮" with Repair and Uninstall
/// (not for a system app). The owner of the centre alone.
/// </summary>
[Page("/store/installed", HubPermissions.Centre, MaxBody = 4096)]
public sealed class InstalledPage(ReadStore read, UpdateAll updateAll) : Page
{
    private StoreView _view = new(null, null, "docker_off", null, false, false, [], []);

    public override async ValueTask Load(PageContext c)
    {
        var result = await c.Run(read, default);
        if (!result.Ok) { c.Fail(result.Error!); return; }
        _view = result.Value;
    }

    public override async ValueTask<PageResult> Post(PageContext c, FormData form)
    {
        var result = await c.Run(updateAll, default);
        return result.Ok ? PageResult.Redirect("/store/installed") : PageResult.Again(result.Error!);
    }

    public override void Define(PageBody page)
    {
        page.Title("store.installed_title");
        if (_view.Problem is { } problem)
        {
            page.Add(new Notice("warn", new T(StoreRules.ProblemKey(problem))));
            return;
        }
        if (Form.Problem is not null) page.Add(new ProblemNotice(Form.Problem));
        page.Add(new LiveRegion(InstallJob.RegionName, InstalledPart.At, InstallJob.Stream, new InstalledList(_view)));
    }
}

/// <summary>The list alone, asked by the live region when the poll says a job moved. The owner of the centre alone, the same read as the page.</summary>
[Part(InstalledPart.At, HubPermissions.Centre)]
public sealed class InstalledPart(ReadStore read) : Part
{
    public const string At = "/store/installed/part";
    private StoreView _view = new(null, null, "docker_off", null, false, false, [], []);

    public override string? TitleKey => "store.installed_title";

    public override async ValueTask Load(PageContext c)
    {
        var result = await c.Run(read, default);
        if (!result.Ok) { c.Fail(result.Error!); return; }
        _view = result.Value;
    }

    public override IComponent Define() => new InstalledList(_view);
}

/// <summary>The head of what waits, "Update all" and the rows.</summary>
internal sealed class InstalledList(StoreView view) : IComponent
{
    public void Write(ref Html h)
    {
        var language = h.Texts.Language;
        var installed = view.Apps.Where(a => a.Installed).ToList();
        var waiting = view.Waiting ?? [];
        bool Runs(StoreApp a) => view.Running?.Any(r => r.App == a.Id) == true || waiting.Contains(a.Id);
        var sorted = installed.OrderByDescending(a => StoreShelves.UpdateReady(a) || Runs(a)).ThenBy(a => a.Label, StringComparer.OrdinalIgnoreCase).ToList();
        var updates = installed.Count(StoreShelves.UpdateReady);
        var running = installed.Count(Runs);
        var state = running > 0 ? UpdateHeroState.Running : updates > 0 ? UpdateHeroState.Ready : UpdateHeroState.Done;
        var now = view.Running?.FirstOrDefault(r => installed.Any(a => a.Id == r.App));          // an install of an app that is not here yet is no update
        new UpdateHero(state, running > 0 ? running : updates)
        {
            Why = h.Plain("store.installed_why").Replace("{n}", installed.Count.ToString(System.Globalization.CultureInfo.InvariantCulture), StringComparison.Ordinal),
            Percent = now is null ? 0 : StoreTimeline.Progress(now) is var (done, total) ? done * 100 / total : 0,
            Now = now is null ? null : now.Label,
        }.Write(ref h);
        if (updates > 1 && running == 0) new El(Tag.Div, new PostButton("/store/installed", "store.update_all") { Kind = ButtonKind.Primary, IconName = "upload", Mini = false, Confirms = UpdateAll.Purpose }).Class("cluster").Write(ref h);
        if (sorted.Count == 0) { new Card(null, new Muted(new T("store.installed_none"))).Write(ref h); return; }
        var (waits, failedWord) = (h.Plain("store.queued"), h.Plain("store.job.failed"));
        var words = h.Texts;
        string Word(string key) => System.Net.WebUtility.HtmlDecode(System.Text.Encoding.UTF8.GetString(words.Get(key)));
        new UpdateList([.. sorted.Select(a => Row(a, language, waits, failedWord, Word))]).Write(ref h);
        if (running > 0) new NoScriptRefresh(3).Write(ref h);
    }

    private UpdateRow Row(StoreApp a, string language, string waits, string failedWord, Func<string, string> word)
    {
        var page = "/store/" + a.Id + "/install";
        var update = StoreShelves.UpdateReady(a);
        var job = view.Running?.FirstOrDefault(r => r.App == a.Id);
        var queued = view.Waiting?.Contains(a.Id) == true;
        var failed = update && job is null && !queued && a.LastState == "failed";
        var (done, total) = job is null ? (0, 1) : StoreTimeline.Progress(job);
        var running = a.About?.RunningVersion;
        List<MenuItem> menu = [];
        if (!a.Linked && !a.Foreign && StoreRules.Connectable(a.Id)) menu.Add(MenuItem.Link("store.connect_app", "/store/" + a.Id + "/connect", Ic.Link));
        if (update && a.OpenAt is { } there) menu.Add(MenuItem.Link("store.open", there, Ic.External));
        if (!a.System)
        {
            menu.Add(MenuItem.Link("store.repair", "/store/" + a.Id + "/reinstall", Ic.Refresh, dialog: true));
            menu.Add(MenuItem.Link("store.uninstall", "/store/" + a.Id + "/uninstall", Ic.Trash, dialog: true));
        }
        return new UpdateRow(a.Label, page)
        {
            Id = a.Id, ImageHref = StoreLook.Picture(a.Id, a.HasIcon), Symbol = "grid",
            From = update ? running : null, To = update ? a.Version : running ?? a.Version,
            State = job is not null || queued ? UpdateRowState.Running : failed ? UpdateRowState.Failed : UpdateRowState.Ready,
            Step = job is null ? 0 : Math.Min(4, done * 5 / total), StepPercent = job is null ? 0 : done * 5 % total * 100 / total, Percent = job is null ? 0 : done * 100 / total,
            Now = queued ? waits : job is not null ? word(StoreTimeline.StepKey(job.Steps.FirstOrDefault(s => s.State == "run")?.Key ?? "start")) : failed ? failedWord : null,
            ActionAddress = update ? "/store/" + a.Id + "/reinstall" : null, ActionFields = [("back", "installed")], Confirms = Reinstall.Purpose,
            Open = !update && a.OpenAt is { } at ? new LinkButton(at, "store.open", ButtonKind.Outline) { IconName = Ic.External, NewTab = true, Mini = true } : null,
            More = menu.Count > 0 ? new Menu("shell.head_more", [.. menu]) : null,
            Notes = update && a.About?.Notes?.For(language) is { } text ? new UpdateNotes(a.Label + " " + a.Version, StoreLook.Notes(text)) : null,
        };
    }
}

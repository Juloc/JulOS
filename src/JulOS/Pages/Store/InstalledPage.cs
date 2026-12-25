using Base.Service;
using Base.Ui;
using JulOS.Hub;

namespace JulOS.Store;

/// <summary>
/// The installed apps (decision 150): one plain list, updates first, built from the base's update parts. An update runs in its row with its steps; "Update all" rolls them out one after another; every row opens its app's page, has Open and the "⋮" every row has. The owner of the centre alone.
/// </summary>
[Page("/store/installed", HubPermissions.Centre, MaxBody = 4096)]
public sealed class InstalledPage(ReadStore read, UpdateAll updateAll, StoreMemory memory, TextCatalog texts) : Page
{
    private StoreView _view = new(null, null, "docker_off", null, false, false, [], []);

    public override async ValueTask Load(PageContext c)
    {
        var result = await c.Run(read, default);
        if (!result.Ok) { c.Fail(result.Error!); return; }
        _view = result.Value.In(StoreWords.LanguageOf(texts, c));
    }

    public override async ValueTask<PageResult> Post(PageContext c, FormData form)
    {
        var result = await c.Run(updateAll, default);
        return StoreKeys.Stay(c, form, memory, StoreMemory.All, result.Ok ? null : result.Error) ?? (result.Ok ? PageResult.Redirect("/store/installed") : PageResult.Again(result.Error!));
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
        // "Update all" is the main key of the page's bar (the dock at the bottom, an icon's place in a phone's bar) whenever something waits or runs: it shows the run in itself, "3 of 7"
        var busy = _view.Waiting is { Count: > 0 } || _view.Running?.Any(r => _view.Apps.Any(a => a.Installed && a.Id == r.App)) == true;
        if (busy || _view.Apps.Any(StoreShelves.UpdateReady)) page.Add(new ActionBar(null, null, UpdateAllKey.Of(_view)));
        page.Add(new LiveRegion(InstallJob.RegionName, InstalledPart.At, InstallJob.Stream, new InstalledList(_view, live: false)));
        page.Add(StoreKeys.Count(_view));
    }
}

/// <summary>The list alone, asked by the live region when the poll says a job moved. The owner of the centre alone, the same read as the page.</summary>
[Part(InstalledPart.At, HubPermissions.Centre)]
public sealed class InstalledPart(ReadStore read, TextCatalog texts) : Part
{
    public const string At = "/store/installed/part";
    private StoreView _view = new(null, null, "docker_off", null, false, false, [], []);

    public override string? TitleKey => "store.installed_title";

    public override async ValueTask Load(PageContext c)
    {
        var result = await c.Run(read, default);
        if (!result.Ok) { c.Fail(result.Error!); return; }
        _view = result.Value.In(StoreWords.LanguageOf(texts, c));
    }

    public override IComponent Define() => new InstalledList(_view, live: true);
}

/// <summary>The head of what waits, "Update all" and the rows.</summary>
internal sealed class InstalledList(StoreView view, bool live) : IComponent
{
    public void Write(ref Html h)
    {
        var language = h.Texts.Language;
        var installed = view.Apps.Where(a => a.Installed).ToList();
        var waiting = view.Waiting ?? [];
        bool Runs(StoreApp a) => view.Running?.Any(r => r.App == a.Id) == true || waiting.Contains(a.Id);
        // an app that has just updated keeps its place at the top, so no row moves away under the person
        var sorted = installed.OrderByDescending(a => StoreShelves.UpdateReady(a) || Runs(a) || KeyFacts.Of(a, view).JustDone(view.Now)).ThenBy(a => a.Label, StringComparer.OrdinalIgnoreCase).ToList();
        var updates = installed.Count(StoreShelves.UpdateReady);
        var running = installed.Count(Runs);
        var state = running > 0 ? UpdateHeroState.Running : updates > 0 ? UpdateHeroState.Ready : UpdateHeroState.Done;
        var now = view.Running?.FirstOrDefault(r => installed.Any(a => a.Id == r.App));          // an install of an app that is not here yet is no update
        new UpdateHero(state, running > 0 ? running : updates)
        {
            Why = h.Plain("store.installed_why").Replace("{n}", installed.Count.ToString(System.Globalization.CultureInfo.InvariantCulture), StringComparison.Ordinal),
            Percent = now is null ? 0 : StoreTimeline.Percent(now),
            Now = now is null ? null : now.Label,
        }.Write(ref h);
        if (installed.Any(a => !a.System && !a.RenewKeeps)) new Muted(new T("store.renew_waits")).Write(ref h);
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
        var percent = job is null ? 0 : StoreTimeline.Percent(job);
        var running = a.About?.RunningVersion;
        var key = StoreLook.RowKey(a, view, live);
        return new UpdateRow(a.Label, page)
        {
            Id = a.Id, ImageHref = StoreLook.Picture(a.Id, a.HasIcon), Symbol = "grid",
            From = update ? running : null,
            // the second line names the missing right in words: on a phone the key beside it is round
            To = update ? a.Version : a.Grant is [JulOS.Links.LinkRules.Google] ? string.Join(" \u00b7 ", new[] { running ?? a.Version, word("store.need.google") }.Where(x => x is { Length: > 0 })) : running ?? a.Version,
            State = job is not null || queued ? UpdateRowState.Running : failed ? UpdateRowState.Failed : UpdateRowState.Ready,
            Step = Math.Min(4, percent / 20), StepPercent = percent == 100 ? 100 : percent % 20 * 5, Percent = percent,
            Now = queued ? waits : job is not null ? word(StoreTimeline.StepKey(job.Kind, job.Steps.FirstOrDefault(s => s.State == "run")?.Key)) : failed ? StoreRules.RenewRefusal(a.LastOutcome) ? word("store.failed." + a.LastOutcome) : failedWord : null,
            Do = key.Job, Open = key.Link,
            TwoPlaces = true, DangerInMenu = true,
            Actions = StoreLook.Actions(a, key.Link is not null && a.OpenAt is not null || live && KeyFacts.Of(a, view).JustDone(view.Now) ? MainKey.Open : MainKey.Other, job is not null || queued),
        };
    }
}

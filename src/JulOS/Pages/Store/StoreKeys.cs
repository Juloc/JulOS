using Base.Core;
using Base.Service;
using Base.Ui;
using JulOS.Hub;

namespace JulOS.Store;

/// <summary>Where the keys of a page stand: the cards of the store, the list "Installed" (rows and "Update all"), or the banner of one app's page.</summary>
internal enum KeyPlace { Cards, Rows, Banner }

/// <summary>What one app's key is told by: what the store keeps of its job (<see cref="InstallRow"/>), the queue of "Update all", a refused start and the entry of the docker app.</summary>
internal sealed record KeyFacts(string App, bool Installed, bool Blocked, bool Look, bool Update, bool RenewKeeps, string? OpenAt, InstallRow? Job, bool Queued, InstallRow? Last, string? Refused)
{
    /// <summary>How long a key that installed or updated still is that key (it says "Open" where it ran) and its row keeps its place.</summary>
    public static readonly TimeSpan Fresh = TimeSpan.FromMinutes(10);

    public bool Busy => Job is not null || Queued || Last?.State == "running";

    public bool JustDone(DateTimeOffset now) => Installed && !Update && Last is { State: "done", Kind: "install" or "reinstall", FinishedAt: { } at } && now - at < Fresh;

    public static KeyFacts Of(StoreApp a, StoreView view) => new(a.Id, a.Installed, a.Blocked is not null, a.DockerAccess || (a.Rights ?? []).Any(StoreRules.IsStrong), StoreShelves.UpdateReady(a), a.RenewKeeps, a.OpenAt,
        view.Running?.FirstOrDefault(r => r.App == a.Id), view.Waiting?.Contains(a.Id) == true,
        view.Running?.FirstOrDefault(r => r.App == a.Id) ?? view.Recent.FirstOrDefault(r => r.App == a.Id), view.Refused?.GetValueOrDefault(a.Id));
}

/// <summary>
/// The keys of the store that show their job in themselves (base <see cref="JobKey"/>): one place that says which state, address and words a key has, so a page and the part that follows it write the same key.
/// A press posts the same form as ever (token, owner check of the service); the state comes from what the store keeps, never from the request.
/// </summary>
internal static class StoreKeys
{
    public const string At = "/store/keys";

    /// <summary>The name of the part of a page that carries the number of updates: it differs exactly when the count of the side list does, so the counts of the menu are taken over (the base takes them only with a part that changed).</summary>
    public const string CountPart = "count", ShelvesPart = "shelves";

    public static string Id(string app) => "job-" + app;

    public static bool IsLook(DockerApp a) => a.DockerAccess || (a.HubScopes ?? []).Any(StoreRules.IsStrong);

    /// <summary>The address the keys of a page ask, the same for all of them: the place, and what the post of a card needs to lead back to the very list.</summary>
    public static string Source(KeyPlace place, IReadOnlyList<(string Name, string Value)> back, string? app = null)
    {
        var query = new List<string> { "at=" + place.ToString().ToLowerInvariant() };
        if (app is not null) query.Add("app=" + Uri.EscapeDataString(app));
        query.AddRange(back.Where(b => b.Name != "back").Select(b => b.Name + "=" + Uri.EscapeDataString(b.Value)));
        return At + "?" + string.Join('&', query);
    }

    /// <summary>A finished job becomes "Open": a path of JulOS that leads to the app (<see cref="OpenAppPage"/>), in a new tab as every "Open" of the store.</summary>
    private static JobKeyState Done(string app) => JobKeyState.Done(href: "/store/" + app + "/open", newTab: true);

    public static JobKeyState State(KeyFacts f)
    {
        if (f.Job is { } job)
        {
            var percent = job.Percent is not null ? StoreTimeline.Percent(job) : StoreTimeline.Percent(job) is > 0 and var counted ? counted : (int?)null;
            return JobKeyState.Running(percent);
        }
        if (f.Queued) return JobKeyState.Waiting;
        if (f.Last?.State == "running") return JobKeyState.Running();
        if (f.Update && !f.RenewKeeps) return JobKeyState.Locked("store.renew_waits");
        var failed = f.Last is { State: "failed" } && f.Last.Kind != "uninstall" && (f.Update || !f.Installed);
        if (f.Update || !f.Installed && !f.Blocked && !f.Look)
        {
            if (f.Refused is { } code) return JobKeyState.Failed(code);
            if (failed && f.Last!.Why is { } why) return JobKeyState.Failed("store.job.why", ("why", why));          // the docker app's own reason, as text
            if (failed) return JobKeyState.Failed(StoreRules.RenewRefusal(f.Last!.Outcome) ? "store.failed." + f.Last.Outcome : "store.job.failed");
            return JobKeyState.Ready;
        }
        // an app that asks for strong rights is read on its page before it is installed (decision 117): the key leads there, it never posts
        if (!f.Installed) return JobKeyState.Done("store.details", "/store/" + f.App + "/install");
        return f.OpenAt is null ? JobKeyState.Done() : Done(f.App);
    }

    public static JobKey Key(KeyFacts f, KeyPlace place, IReadOnlyList<(string Name, string Value)> back)
    {
        // the form stays the one of the job the key started (an install that has ended is still the install's form), so the key keeps its nodes
        var install = f.Job?.Kind == "install" || !f.Installed || !f.Update && f.Last?.Kind == "install";
        var state = State(f);
        return new JobKey("/store/" + f.App + (install ? "/install" : "/reinstall"), install ? "store.install" : "store.update")
        {
            Id = Id(f.App),
            State = state,
            IconName = install ? "download" : Ic.Refresh,
            // the main colour only while there is something to press: the fill of a running job and "Open" stand on a plain key
            Kind = place != KeyPlace.Rows && state.Name == "ready" ? ButtonKind.Primary : ButtonKind.Outline,
            Fields = [("quick", "1"), .. back],
            Confirms = install ? null : Reinstall.Purpose,
            Question = place == KeyPlace.Banner && !install ? "/store/" + f.App + "/reinstall?as=update" : null,
            // a row stands in the list's live region, which writes its state: it never asks by itself
            Source = place == KeyPlace.Rows ? null : Source(place, back, place == KeyPlace.Banner ? f.App : null),
            Stream = place == KeyPlace.Rows ? null : InstallJob.Stream,
            Region = place == KeyPlace.Rows ? null : InstallJob.RegionName,
            Parts = place switch { KeyPlace.Cards => [ShelvesPart, CountPart], KeyPlace.Rows => [CountPart], _ => ["banner", "jobarea", "facts", "past", CountPart] },
            OpenKey = !f.Installed && f.Look ? "store.details" : "store.open",
            PhoneRound = place != KeyPlace.Banner,
        };
    }

    /// <summary>The number of updates, unseen, as the named part <see cref="CountPart"/>.</summary>
    public static IComponent Count(StoreView view) => Hidden(view.Apps.Count(StoreShelves.UpdateReady));

    /// <summary>The same on the page of one app, which does not know the number: it differs with every job that starts or ends.</summary>
    public static IComponent Count(IReadOnlyList<InstallRow> history) => Hidden(history.Count * 2 + history.Count(r => r.State == "running"));

    private static IComponent Hidden(int number) => new SwapPart(CountPart, new Markup((ref Html h) =>
    {
        h.Open(Tag.Span); h.Flag(Attr.Hidden); h.Number(number); h.Close(Tag.Span);
    }));

    /// <summary>The fields a card's post carries, so it leads back to the very list: the search, the categories and the view of the page.</summary>
    public static IReadOnlyList<(string Name, string Value)> Back(string search, IEnumerable<string> categories, string? view)
    {
        List<(string, string)> back = [("back", "store")];
        if (search.Length > 0) back.Add(("q", search));
        back.AddRange(categories.Select(c => ("cat", c)));
        if (view == "small") back.Add(("view", view));
        return back;
    }

    /// <summary>
    /// Where a key's post leads back to, only for a press the script of the key sent (it asks for <c>text/html</c> alone; a browser that posts a form asks for more): the list it stands on, built here from fixed paths and escaped
    /// words, never an address of the request. A refused start is kept for the key to say (<see cref="StoreMemory.Refuse"/>). Null: answer as without script.
    /// </summary>
    public static PageResult? Stay(PageContext c, FormData form, StoreMemory memory, string app, Error? error)
    {
        if (c.Request.Headers.Accept.ToString() != "text/html") return null;
        var back = form.Get("back");
        if (back is not ("store" or "installed")) return null;
        if (error is null) memory.Unrefuse(app);
        else memory.Refuse(app, error.Code.StartsWith("store.", StringComparison.Ordinal) ? "err." + error.Code : "store.job.failed");
        if (back == "installed") return PageResult.Redirect("/store/installed");
        var query = string.Join('&', Back(form.Get("q") is { Length: <= 100 } q ? q : "", form.GetAll("cat").Where(x => x.Length <= 100).Take(30), form.Get("view")).Skip(1).Select(b => b.Name + "=" + Uri.EscapeDataString(b.Value)));
        return PageResult.Redirect(query.Length > 0 ? "/store?" + query : "/store");
    }
}

/// <summary>"Update all" as a key that counts itself. The page's bar writes its actions twice (the phone's top bar and the computer's dock), so every writing has an id of its own.</summary>
internal sealed class UpdateAllKey(StoreView view) : IComponent
{
    private int _written;

    public void Write(ref Html h)
    {
        var installed = view.Apps.Where(a => a.Installed).ToList();
        var updates = installed.Where(StoreShelves.UpdateReady).ToList();
        var running = view.Running?.Where(r => installed.Any(a => a.Id == r.App)).ToList() ?? [];
        var waiting = view.Waiting ?? [];
        var batch = view.Batch ?? [];
        var state = updates.Count == 0 ? JobKeyState.Done() : !updates.All(a => a.RenewKeeps) ? JobKeyState.Locked("store.renew_waits")
            : view.Refused?.GetValueOrDefault(StoreMemory.All) is { } code ? JobKeyState.Failed(code) : JobKeyState.Ready;
        if (running.Count > 0 || waiting.Count > 0)
        {
            var left = waiting.Count + running.Count(r => !waiting.Contains(r.App));
            var total = Math.Max(batch.Count, left);
            var done = total - left;
            var now = running.Count > 0 ? StoreTimeline.Percent(running[0]) : 0;
            state = JobKeyState.Running(total > 0 ? (done * 100 + now) / total : null, step: Math.Min(done + 1, total), of: total);
        }
        new JobKey("/store/installed", "store.update_all")
        {
            Id = "job-all-" + ++_written,
            State = state,
            Kind = ButtonKind.Primary,
            Fields = [("back", "installed")],
            Confirms = UpdateAll.Purpose,
            Source = StoreKeys.Source(KeyPlace.Rows, [("back", "installed")]),
            Stream = InstallJob.Stream,
            Region = InstallJob.RegionName,
            Parts = [StoreKeys.CountPart],
            Counts = true,
            PhoneRound = true,
        }.Write(ref h);
    }
}

/// <summary>
/// The one part of the store that answers every key of a page (the base's <see cref="JobKey"/> asks it when the store's stream names its region): the same keys, by their ids, from the same read as the page. The owner of the centre alone,
/// checked by the guard and again by the service.
/// </summary>
[Part(StoreKeys.At, HubPermissions.Centre)]
public sealed class StoreKeysPart(ReadStore read, TextCatalog texts) : Part
{
    private StoreView _view = new(null, null, "docker_off", null, false, false, [], []);
    private KeyPlace _place;
    private string _app = "";
    private IReadOnlyList<(string Name, string Value)> _back = [];

    public override string? TitleKey => "store.title";

    public override async ValueTask Load(PageContext c)
    {
        _place = c.Query("at") switch { "rows" => KeyPlace.Rows, "banner" => KeyPlace.Banner, _ => KeyPlace.Cards };
        _app = c.Query("app") ?? "";
        var search = c.Query("q") ?? "";
        _back = _place switch
        {
            KeyPlace.Rows => [("back", "installed")],
            KeyPlace.Cards => StoreKeys.Back(search.Length > 100 ? search[..100] : search, c.QueryAll("cat").Where(x => x.Length <= 100).Take(30), c.Query("view")),
            _ => [],
        };
        var result = await c.Run(read, default);
        if (!result.Ok) { c.Fail(result.Error!); return; }
        _view = result.Value.In(StoreWords.LanguageOf(texts, c));
    }

    public override IComponent Define()
    {
        var keys = _view.Apps.Where(a => _place != KeyPlace.Banner || a.Id == _app).Select(a => (IComponent)StoreKeys.Key(KeyFacts.Of(a, _view), _place, _back)).ToList();
        if (_place == KeyPlace.Rows)
        {
            var all = new UpdateAllKey(_view);
            keys.Add(all);
            keys.Add(all);
        }
        return new El(Tag.Div, [.. keys]);
    }
}

/// <summary>
/// "Open" of a finished key: leads to the app, at the address JulOS itself holds for it (the origin of its live link, else the one the store confirmed: <see cref="ReadStore.OpenAt"/>), never an address of the request. An app with none
/// leads to its page. The owner of the centre alone.
/// </summary>
[Page("/store/{app}/open", HubPermissions.Centre)]
public sealed class OpenAppPage(ReadStore read) : Page
{
    public override async ValueTask Load(PageContext c)
    {
        var app = c.Route("app") ?? "";
        var result = await c.Run(read, default);
        if (!result.Ok) { c.Fail(result.Error!); return; }
        if (result.Value.Apps.FirstOrDefault(a => a.Id == app) is { OpenAt: { } at }) c.File(new Leave(at));
        else c.Redirect(StoreRules.AppOk(app) ? "/store/" + app + "/install" : "/store");
    }

    public override void Define(PageBody page) { }

    private sealed class Leave(string to) : IFileAnswer
    {
        public Task ExecuteAsync(HttpContext ctx)
        {
            ctx.Response.StatusCode = StatusCodes.Status303SeeOther;
            ctx.Response.Headers.Location = to;
            ctx.Response.Headers["Referrer-Policy"] = "no-referrer";
            ctx.Response.Headers.CacheControl = "no-store";
            return Task.CompletedTask;
        }

        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }
}

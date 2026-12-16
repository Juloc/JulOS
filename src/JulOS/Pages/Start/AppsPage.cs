using System.Globalization;
using Base.Core;
using Base.Service;
using Base.Ui;
using Base.Web;
using JulOS.Hub;
using JulOS.Setup;
using JulOS.Store;

namespace JulOS.Start;

/// <summary>
/// The step "apps" of the guided setup (decision 135): the apps of the store's catalog (the store's own read, <see cref="ReadStore"/>) as tiles to tick, one press that starts the installs the store's own way (<see cref="InstallApp"/>, the tile's one tap, no address asked: the proposal of
/// the docker app and Caddy), and then the progress of those installs as the store shows it (the rows of <see cref="InstallJob"/> as a live region and bars) with "you can go on". Nothing is built twice (C-14): the catalog, the install and the progress are the store's. Where the
/// docker app does not answer the page says what is missing and the step may be put off. The owner alone.
/// </summary>
// Budget: the catalog asks the docker app once; the progress is one read of the store's rows
[Budget(Calls = 3, Trips = 8)]
[Page(Address, HubPermissions.Centre, MaxBody = 4096)]
public sealed class AppsPage(ReadStore catalog, ReadSetupInstalls installs, InstallApp install) : Page
{
    public const string Address = "/start/apps", PanelPart = "/start/apps/panel";
    private const string Key = SetupSteps.Apps;
    /// <summary>How many installs one press starts.</summary>
    public const int MaxPerPost = 6;
    private int _rest;

    private StoreView _store = new(null, null, "docker_off", null, false, false, [], []);
    private IReadOnlyList<InstallRow> _rows = [];
    private IReadOnlyList<Guid> _jobs = [];
    private ChoiceCheck[] _tiles = [];

    /// <summary>The ids of the installs this visit follows: the address says them (<c>jobs=</c>), at most <see cref="ReadSetupInstalls.Max"/>.</summary>
    internal static IReadOnlyList<Guid> JobsOf(string? text) =>
        [.. (text ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).Select(s => Guid.TryParse(s, out var id) ? id : Guid.Empty).Where(id => id != Guid.Empty).Distinct().Take(ReadSetupInstalls.Max)];

    /// <summary>The apps the owner may tick: not there yet, not the system's own, not of another platform and not blocked by the docker app.</summary>
    internal static IEnumerable<StoreApp> Offered(StoreView view) => view.Apps.Where(a => !a.Installed && !a.System && !a.Foreign && a.Blocked is null && !(a.LastState == "running"));

    private sealed class Summary(AppSummary summary) : IComponent
    {
        public void Write(ref Html h) { if (summary.For(h.Texts.Language) is { } text) h.Text(text); }
    }

    public override async ValueTask Load(PageContext c)
    {
        _jobs = JobsOf(c.Query("jobs"));
        _rest = int.TryParse(c.Query("rest"), System.Globalization.NumberStyles.None, CultureInfo.InvariantCulture, out var n) && n is > 0 and <= 99 ? n : 0;
        if (_jobs.Count > 0)
        {
            var read = await c.Run(installs, _jobs);
            if (!read.Ok) { c.Fail(read.Error!); return; }
            _rows = read.Value;
            return;
        }
        var result = await c.Run(catalog, default);
        if (!result.Ok) { c.Fail(result.Error!); return; }
        _store = result.Value;
        _tiles = [.. Offered(_store).Select(a => new ChoiceCheck(a.Id, a.Label, a.Summary is { } s ? new Summary(s) : null))];
    }

    public override async ValueTask<PageResult> Post(PageContext c, FormData form)
    {
        if (form.Get("do") == "go") return PageResult.Redirect(SetupFrame.AfterStep(Key));
        var shown = await c.Run(catalog, default);
        if (!shown.Ok) return PageResult.Fail(shown.Error!);
        var offered = Offered(shown.Value).Select(a => new ChoiceCheck(a.Id, a.Label)).ToArray();
        var ticked = ChoiceChecks.Read(form, "app", offered);
        if (ticked.Count == 0) return PageResult.Again(new Error(ErrorKind.Invalid, "invalid", "Some fields are not valid.", new Dictionary<string, string> { ["app"] = "start.apps.none" }));
        List<Guid> started = [];
        Error? first = null;
        // at most MaxPerPost installs start with one press (each is a call to the docker app and a row of its own); the rest is said and can be started next
        var rest = Math.Max(0, ticked.Count - MaxPerPost);
        foreach (var app in ticked.Take(MaxPerPost))
        {
            var one = await c.Run(install, new InstallInput(app, null, null, false));
            if (one.Ok) started.Add(one.Value); else first ??= one.Error;
        }
        if (started.Count == 0) return PageResult.Again(first!);
        return PageResult.Redirect(StartParts.Own(Key) + "&jobs=" + string.Join(',', started.Select(id => id.ToString("D"))) + (rest > 0 ? "&rest=" + rest.ToString(CultureInfo.InvariantCulture) : ""));
    }

    public override void Define(PageBody page)
    {
        StartParts.Head(page, "start.apps.title", _jobs.Count > 0 ? "start.apps.sub_running" : "start.apps.sub");
        const string id = "start-apps";
        if (_jobs.Count > 0) { DefineProgress(page, id); return; }
        List<IComponent> body = [new ProblemNotice(Form.Problem), StartParts.Key(Key)];
        if (_store.Problem is { } problem)
        {
            body.Add(new Notice("warn", new T(StoreRules.ProblemKey(problem))));
            body.Add(new El(Tag.Div, new LinkButton("/store/settings", "store.settings", ButtonKind.Outline) { IconName = Ic.Sliders }).Class("cluster"));
            body.Add(StartParts.End(Key, null, true));
        }
        else if (_tiles.Length == 0)
        {
            body.Add(new Notice("info", new T("start.apps.empty")));
            body.Add(StartParts.End(Key, null, true));
        }
        else
        {
            body.Add(new El(Tag.P, new Say("start.apps.intro", ("n", _tiles.Length.ToString(CultureInfo.InvariantCulture)))).Class("muted"));
            body.Add(new ChoiceChecks("app", "start.apps.choose", Form, _tiles));
            body.Add(StartParts.End(Key, new Button("start.apps.install", ButtonKind.Primary) { IconName = Ic.Right }, true));
        }
        page.Add(new Card(null, new Form(Address + "?" + SetupFrame.Param + "=" + Key, [.. body]) { Id = id }));
    }

    private void DefineProgress(PageBody page, string id)
    {
        var running = _rows.Any(r => r.State == "running");
        List<IComponent> body =
        [
            StartParts.Key(Key),
            InstallsPanel.Region(_rows, _jobs),
            .. _rest > 0 ? new IComponent[] { new Notice("info", new Say("start.apps.rest", ("max", MaxPerPost.ToString(CultureInfo.InvariantCulture)), ("n", _rest.ToString(CultureInfo.InvariantCulture)))), new El(Tag.Div, new LinkButton(StartParts.Own(Key), "start.apps.more", ButtonKind.Tonal)).Class("cluster") } : Array.Empty<IComponent>(),
            new El(Tag.P, new T("start.apps.go_on")).Class("field-hint"),
            StartParts.End(Key, new Button("start.next", ButtonKind.Primary) { IconName = Ic.Right, Name = "do", Value = "go" }, false),
        ];
        if (running) body.Add(new NoScriptRefresh(3));
        page.Add(new Card(null, new Form(Address + "?" + SetupFrame.Param + "=" + Key, [.. body]) { Id = id }));
    }
}

/// <summary>The installs of the guide as one panel: a row for each (the app, how far, a badge) and a bar each, from the store's own reading of the job (<see cref="InstallJob.Progress"/>). The region is the store's (<see cref="InstallJob.RegionName"/> on the store's stream): when its poll tells that a job moved, the part below is asked again.</summary>
internal static class InstallsPanel
{
    public static IComponent Panel(IReadOnlyList<InstallRow> rows)
    {
        List<IComponent> rowList = [];
        List<IComponent> bars = [];
        foreach (var row in rows)
        {
            var p = InstallJob.Progress(row);
            var kind = row.State == "done" ? "ok" : row.State == "failed" ? "danger" : "wait";
            rowList.Add(new ListRow(new AppLead(row.Label), new Text(row.Label), new T("start.apps.state." + row.State), new Badge("start.apps.badge." + row.State, kind)));
            var shown = row.State == "done" ? p.Total : p.Done;
            bars.Add(new Meter(Math.Min(shown, Math.Max(p.Total, 1)), Math.Max(p.Total, 1)) { LabelText = row.Label, Tone = row.State == "failed" ? "danger" : "" });
        }
        return new El(Tag.Div, new RowList(rowList), new El(Tag.Div, [.. bars]).Class("stack").Class("s")).Class("stack");
    }

    public static LiveRegion Region(IReadOnlyList<InstallRow> rows, IReadOnlyList<Guid> jobs) =>
        new(InstallJob.RegionName, AppsPage.PanelPart + "?jobs=" + string.Join(',', jobs.Select(j => j.ToString("D"))), InstallJob.Stream, Panel(rows));
}

/// <summary>The panel alone, asked by the live region when the store's poll says a job moved. The owner alone, the same read as the page.</summary>
[Part(AppsPage.PanelPart, HubPermissions.Centre)]
public sealed class AppsPanelPart(ReadSetupInstalls read) : Part
{
    private IReadOnlyList<InstallRow> _rows = [];

    public override string? TitleKey => "start.apps.title";

    public override async ValueTask Load(PageContext c)
    {
        var result = await c.Run(read, AppsPage.JobsOf(c.Query("jobs")));
        if (!result.Ok) { c.Fail(result.Error!); return; }
        _rows = result.Value;
    }

    public override IComponent Define() => InstallsPanel.Panel(_rows);
}

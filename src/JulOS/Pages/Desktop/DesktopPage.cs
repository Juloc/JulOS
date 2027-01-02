using Base.Core;
using Base.Service;
using Base.Ui;
using Base.Web;
using Base.Web.Desk;

namespace JulOS.Desktop;

/// <summary>
/// The desktop at <c>/</c> (docs/ON-BASE.md step 5, decision 62; the recipe is "The parts of a desktop" of base/GUIDE.md): the base's <see cref="DeskFrame"/> with the person's apps, the widgets, the live windows of this device and the search of every source. The person's layout is
/// read by <see cref="ReadDesk"/> (the one service call); the apps and the origins a window may show come from memory (<see cref="DeskMemory"/>), and so do the widgets of the linked apps (<see cref="AboutMemory"/>, decision 68), so the page asks no further question. Without script the grid is a list of links and every change of the desk is a form
/// that comes to <see cref="Post"/> and is handed to <see cref="ChangeDesk"/> (PAGE-01). A window shows only an app the person has a tile for, at the address JulOS holds for it, never one the stored layout names (SEC-02).
/// </summary>
// with accounts kept on the browser one more check, at most five sessions and the person's sub (base decision 1156)
[Budget(Calls = 4, Trips = 10)]
[Page("/", Permissions.Session, Workspace = Workspace.Desktop, MaxBody = 8192)]
public sealed class DesktopPage(ReadDesk readDesk, ChangeDesk changeDesk, DeskMemory memory, AboutMemory about, DeskFrames frames, BaseAppOptions options, Base.Accounts.PasskeySite site, ReadClosedApps readClosed, ReadDeskPerson readPerson, AppId app) : Page
{
    private DeskState _desk = DeskState.Empty;
    private IReadOnlyList<AppEntry> _apps = [];
    private IReadOnlyList<WidgetEntry> _widgets = [];
    private string? _query;
    private bool _pick;
    private string? _open;
    private IReadOnlyList<string> _closed = [];          // the addresses of the apps kept closed here (several accounts)
    private IReadOnlyList<string> _closedNames = [];
    private IReadOnlyList<string> _oldNames = [];          // closed because they are too old to be told who is meant
    private string? _as;          // the person the apps are opened for, while several accounts are kept

    public override async ValueTask Load(PageContext c)
    {
        var result = await c.Run(readDesk, default);
        if (!result.Ok) { c.Fail(result.Error!); return; }
        _desk = DeskRedirect.Apply(result.Value, memory.MachinesAppFor(c.Caller!.UserId));
        _apps = memory.AppsFor(c.Caller!);
        var closed = await c.Run(readClosed, default);
        if (!closed.Ok) { c.Fail(closed.Error!); return; }
        _closed = memory.AddressesOf(closed.Value.Apps);
        if (Cookies.ReadKept(app, c.Request) is { Length: > 0 } tokens)
        {
            var person = await c.Run(readPerson, tokens);
            if (!person.Ok) { c.Fail(person.Error!); return; }
            _as = person.Value.Sub;
        }
        // while several accounts are kept, an app that cannot be told who is meant stays closed too
        IReadOnlyList<string> old = _as is null ? [] : [.. _apps.Select(a => DeskFrames.OriginOf(a.Href)).OfType<string>().Distinct().Where(about.TooOld).Select(o => o + "/")];
        _closedNames = [.. _apps.Where(a => Under(a.Href, _closed)).Select(a => a.Name).Distinct()];
        _oldNames = [.. _apps.Where(a => !Under(a.Href, _closed) && Under(a.Href, old)).Select(a => a.Name).Distinct()];
        _closed = [.. _closed, .. old];
        // a closed app is no window, no widget and no way out: its tile stays on the desk and leads back to the desk, which says why
        if (_closed.Count > 0) _apps = [.. _apps.Select(a => Closed(a.Href) ? a with { Href = "/" } : a)];
        _query = c.Query("q");
        _pick = c.Query("widgets") == "1";
        _open = c.Query("open");        // a visit to /hosts from the address bar comes back as /?open=/hosts (decisions 502 and 503 of the base)
        // the widgets of this server, and those the apps with a tile tell in their /api/about, only for an app whose address a window may frame (the frame is their one way in, SHELL-04)
        _widgets = [.. WidgetCatalog.Own(options, c), .. about.Entries(_apps, Origins(), memory.LanguageOf(c.Caller!))];
    }

    public override async ValueTask<PageResult> Post(PageContext c, FormData form)
    {
        var change = DeskChange.FromForm(form);
        var result = await c.Run(changeDesk, change);
        // a pin stored under the machines app's own id shows on the machines tile: taking the tile away takes that one too
        if (result.Ok && DeskRedirect.TakesAway(change.Kind, change.Value, change.Name, change.On) && memory.MachinesAppFor(c.Caller!.UserId) is { } machines)
            result = await c.Run(changeDesk, change with { Value = machines.ToString("D") });
        return result.Ok ? PageResult.Redirect("/") : PageResult.Fail(result.Error!);
    }

    /// <summary>One notice for all closed apps, not one each: on a phone five of them covered the desk.</summary>
    private IEnumerable<Say> ClosedAlert() => _closedNames.Count == 0 ? [] : [new Say("desktop.app_closed", ("app", string.Join(", ", _closedNames)))];

    private bool Closed(string href) => Under(href, _closed);

    private static bool Under(string href, IReadOnlyList<string> addresses) => addresses.Any(a => href.StartsWith(a, StringComparison.Ordinal));

    private IReadOnlyList<string> Origins() => _closed.Count == 0 ? [.. frames.Origins()] : [.. frames.Origins().Where(o => !Closed(o.TrimEnd('/') + "/"))];

    public override void Define(PageBody page)
    {
        var origins = Origins();
        var windows = new List<DeskWin>();
        var places = new AppEntry("julos", "JulOS", DeskPlaces.IconHref, "/", Symbol: "home");
        foreach (var w in _desk.Windows)
        {
            // a window of JulOS's own pages comes back only at a path of a tile the person has (or below it): a layout cannot make the desk show a place they may not open or an address JulOS did not choose (SEC-02)
            if (w.App == places.Id)
            {
                if (DeskPlaces.IsOwnPlace(_apps, w.Href)) windows.Add(new DeskWin(DeskPlaces.PictureOf(places, _apps, w.Href), w, new El(Tag.Div, new LinkButton(w.Href, "desktop.open_app", ButtonKind.Outline) { IconName = Ic.External })) { Live = true });
                continue;
            }
            // the app comes from the person's own tiles and its origin from JulOS: a layout that names an address elsewhere gets the app's own start (SEC-02)
            if (_apps.FirstOrDefault(a => a.Id == w.App) is not { } app || !app.Href.StartsWith("https://", StringComparison.Ordinal) && !app.Href.StartsWith("http://", StringComparison.Ordinal)) continue;
            var placed = w with { Href = DeskPlaces.Back(app.Href, w.Href) };
            windows.Add(new DeskWin(app, placed, new El(Tag.Div, new LinkButton(app.Href, "desktop.open_app", ButtonKind.Outline) { IconName = Ic.External })) { Live = true });
        }
        var remote = memory.RemoteApp is { } id && _apps.Any(a => a.Id == id) ? id : null;          // only for a person who has the app
        page.Title("start.title").Desktop(new DeskFrame(_desk, _apps, "/")
        {
            Query = _query,
            SearchAt = "/desk/search",          // the base's search page of every source (decision 398)
            Frames = origins,
            AskInstall = "JulOS",          // once, when the browser offers it: the installed window leaves Ctrl+W and Ctrl+T to a remote computer (base decision 970)
            SaveTo = "/api/desk",
            OfferPush = site.Available,          // the switch for this phone at the top of the notices, until it has push (base decision 1079)
            NoticeKeys = true,          // "Mark all read", "Clear all" and "All notifications" as keys under the list (base decision 1048)
            Windows = windows,
            WidgetCatalog = _widgets,
            WidgetsOpen = _pick,
            Alerts = [.. ClosedAlert(), .. _oldNames.Select(n => new Say("desktop.app_old", ("app", n)))],
            As = _as,
            Places = places,        // JulOS's own pages open as windows of the desk (the owner's rule: no ordinary page but the sign-in)
            Open = _open,
            RemoteApp = remote,          // its sessions stand in the taskbar as one group
            RemoteImage = remote is null ? null : Base.Web.FamilyIcons.Path("remote"),
            Asks = remote is not null ? new Dictionary<string, string> { [remote] = $"{DeskAsks.Microphone} {DeskAsks.ClipboardRead} {DeskAsks.Autoplay} {DeskAsks.Keys}" } : new Dictionary<string, string>(),          // the browser still asks before the microphone
            StartImage = Base.Web.FamilyIcons.Path("julos"),        // the start button is the JulOS 3D picture (base decision 850); none: the kit's symbol
        });
    }
}

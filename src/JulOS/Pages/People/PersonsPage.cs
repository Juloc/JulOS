using Base.Accounts;
using Base.Core;
using Base.Service;
using Base.Ui;
using Base.Web.Notifications;
using JulOS.Access;
using JulOS.Hub;

namespace JulOS.People;

/// <summary>
/// The people of JulOS (the owner of the centre): the requests to join an app on top, the list below, the search, and "Invite a person" as a dialog over it. An answer to a request stays on this page and offers its Undo.
/// The people are the base's list (<c>ListPeople</c>), the apps, roles and requests JulOS's own read.
/// </summary>
// Budget: a visit is two reads. A post is a read (the person's name and language for the notice) and the answer, which runs on its own transaction with the history line and the queued logouts, and the notice to the person.
[Budget(Calls = 3, Trips = 16)]
[Page("/persons", HubPermissions.Centre, MaxBody = 4096)]
public sealed class PersonsPage(ReadPeopleAccess access, ListPeople list, ApproveAppRequest approve, RefuseAppRequest refuse, Notifier notifier, TextCatalog texts) : Page
{
    private PeopleAccess _access = default!;
    private IReadOnlyList<PersonListed> _people = [];
    private string _search = "", _state = All, _app = All, _lang = "en";
    private (string Key, string Person, string App, string Undo)? _done;

    /// <summary>The answers of a request.</summary>
    private const string Allow = "allow", Refuse = "refuse";

    /// <summary>The value of a filter that filters nothing.</summary>
    private const string All = "all";

    private static readonly string[] States = [PersonState.Active, PersonState.Blocked, PersonState.Invited, "waiting"];

    public override async ValueTask Load(PageContext c)
    {
        var a = await c.Run(access, default);
        if (!a.Ok) { c.Fail(a.Error!); return; }
        _access = a.Value;
        var people = await c.Run(list, new PeopleQuery(null, 200));
        if (!people.Ok) { c.Fail(people.Error!); return; }
        _lang = c.Caller!.Language ?? "en";
        _search = (c.Query("q") ?? "").Trim();
        _state = c.Query("state") is { } st && States.Contains(st) ? st : All;
        _app = c.Query("app_id") is { } ap && Guid.TryParse(ap, out var only) && _access.Apps.Any(x => x.Id == only) ? ap : All;
        _people = [.. people.Value.Items.Where(Shown).OrderByDescending(p => p.Person.Id == _access.Owner)];

        // the answer just given, named from what was read (the address holds ids alone), and said only while it is still true: a reload after an Undo, or after a change on the person's page, says nothing
        if (c.Query("did") is Allow or Refuse && Guid.TryParse(c.Query("app"), out var appId) && Guid.TryParse(c.Query("user"), out var userId)
            && _access.Apps.FirstOrDefault(x => x.Id == appId) is { } app && people.Value.Items.FirstOrDefault(p => p.Person.Id == userId) is { } person
            && !_access.Requests.Any(r => r.AppId == appId && r.UserId == userId))
        {
            var allowed = c.Query("did") == Allow;
            var has = _access.Roles.Any(r => r.AppId == appId && r.UserId == userId);
            if (allowed != has && !(c.Query("undo") == "0")) return;
            var undo = c.Query("undo") == "0" ? "" : $"/persons/undo/{appId:D}/{userId:D}/{(allowed ? Allow : Refuse)}";
            _done = (allowed ? "persons.allowed_done" : "persons.refused_done", person.Person.Name, app.Name, undo);
        }
    }

    private bool Shown(PersonListed p)
    {
        var id = p.Person.Id;
        if (_search.Length > 0 && !p.Person.Name.Contains(_search, StringComparison.OrdinalIgnoreCase)) return false;
        if (_state == "waiting") { if (p.Person.State != PersonState.Pending && !_access.Requests.Any(r => r.UserId == id)) return false; }
        else if (_state != All && p.Person.State != _state) return false;
        return _app == All || id == _access.Owner || RolesOf(p).Any(r => r.UserId == id && r.AppId == Guid.Parse(_app));
    }

    /// <summary>The roles a person has: given ones, or for an open invitation those it was made for.</summary>
    private IReadOnlyList<PersonRole> RolesOf(PersonListed p) => p.Person.State == PersonState.Invited ? _access.Invited : _access.Roles;

    public override async ValueTask<PageResult> Post(PageContext c, FormData form)
    {
        if (!Guid.TryParse(form.Get("app"), out var appId) || !Guid.TryParse(form.Get("user"), out var userId)) return PageResult.Fail(Error.NotFound());
        var a = await c.Run(access, default);
        if (!a.Ok) return PageResult.Fail(a.Error!);
        if (a.Value.Requests.FirstOrDefault(r => r.AppId == appId && r.UserId == userId) is not { } request) return PageResult.Redirect("/persons", "persons.request_gone");
        var allow = form.Get("do") == Allow;
        var role = a.Value.Apps.FirstOrDefault(x => x.Id == appId)?.DefaultRole;
        // a person who had a role in the app already loses it by an Undo, so none is offered then
        var had = a.Value.Roles.Any(r => r.AppId == appId && r.UserId == userId);
        var done = allow ? await c.Run(approve, new RequestDecision(appId, userId, role)) : await c.Run(refuse, new RequestDecision(appId, userId, null));
        if (!done.Ok) return done.Error!.Code == "access.request_missing" ? PageResult.Redirect("/persons", "persons.request_gone") : PageResult.Fail(done.Error);
        if (allow) await TellAsync(request, c.Ct);
        return PageResult.Redirect($"/persons?did={(allow ? Allow : Refuse)}&app={appId:D}&user={userId:D}{(had ? "&undo=0" : "")}");
    }

    /// <summary>The person hears of the yes in their own language ("you get told" on the page of a refused sign-in).</summary>
    private Task TellAsync(WaitingRequest r, CancellationToken ct)
    {
        var set = texts.For(r.Lang);
        static string Plain(TextSet set, string key) => System.Net.WebUtility.HtmlDecode(System.Text.Encoding.UTF8.GetString(set.Get(key)));
        var body = Plain(set, "persons.notice_body").Replace("{app}", new string([.. r.AppName.Where(x => !char.IsControl(x))]));
        return notifier.SendAsync(r.UserId, new NotificationDraft("access", Plain(set, "persons.notice_title"),
            body.Length > NotificationRules.MaxBody ? body[..NotificationRules.MaxBody] : body, "/", "info", "allowed" + r.AppId.ToString("N")), ct);
    }

    private Column<PersonListed>[] Columns =>
    [
        new("people.col.name", (ref Html h, PersonListed p) =>
        {
            h.Open(Tag.Span); h.Class("cluster"u8);
            new Avatar(p.Person.Name) { Size = AvatarSize.Small }.Write(ref h);
            h.Open(Tag.Strong); h.Text(p.Person.Name); h.Close(Tag.Strong);
            h.Close(Tag.Span);
        }) { Link = static (ref Html h, PersonListed p) => h.SetUrl(Attr.Href, "/persons/", p.Person.Id) },
        new("people.col.role", (ref Html h, PersonListed p) => h.T(PersonParts.RoleKey(p.Person, _access.Owner))) { From = ColumnFrom.M, PhoneHide = true },
        new("persons.col.apps", (ref Html h, PersonListed p) => WriteApps(ref h, p)) { PhoneText = AppCount },
        new("people.col.last", static (ref Html h, PersonListed p) => PersonParts.Seen(ref h, p)) { From = ColumnFrom.L },
        new("people.col.state", static (ref Html h, PersonListed p) => Badge.Write(ref h, "people.state." + p.Person.State, PersonParts.StateKind(p.Person.State))) { State = true, PhoneEnd = true },
    ];

    private IReadOnlyList<PersonApp> AppsOf(PersonListed p)
    {
        var roles = RolesOf(p);
        return [.. _access.Apps.Where(a => roles.Any(r => r.UserId == p.Person.Id && r.AppId == a.Id))];
    }

    /// <summary>The words of a phone row: "6 Apps".</summary>
    private string AppCount(PersonListed p)
    {
        if (p.Person.Id == _access.Owner) return PersonParts.Words(texts, _lang, "persons.all_apps");
        var n = AppsOf(p).Count;
        return n == 0 ? PersonParts.Words(texts, _lang, "persons.no_apps")
            : n == 1 ? PersonParts.Words(texts, _lang, "persons.one_app")
            : PersonParts.Words(texts, _lang, "persons.n_apps").Replace("{n}", n.ToString(System.Globalization.CultureInfo.InvariantCulture));
    }

    /// <summary>The apps of a person as small pictures on one line: four and "+n". The owner may use them all.</summary>
    private void WriteApps(ref Html h, PersonListed p)
    {
        if (p.Person.Id == _access.Owner) { h.T("persons.all_apps"); return; }
        var mine = AppsOf(p);
        if (mine.Count == 0) { h.T("persons.no_apps"); return; }
        h.Open(Tag.Span); h.Class("line"u8);
        foreach (var a in mine.Take(4)) PersonParts.Picture(a, AvatarSize.Small, named: true).Write(ref h);
        if (mine.Count > 4) { h.Open(Tag.Span); h.Text("+" + (mine.Count - 4).ToString(System.Globalization.CultureInfo.InvariantCulture)); h.Close(Tag.Span); }
        h.Close(Tag.Span);
    }

    private IComponent Request(WaitingRequest r)
    {
        var app = _access.Apps.FirstOrDefault(a => a.Id == r.AppId);
        var had = _access.Roles.Any(x => x.AppId == r.AppId && x.UserId == r.UserId);
        (string, string)[] Fields(string what) => [("do", what), ("app", r.AppId.ToString("D")), ("user", r.UserId.ToString("D"))];
        return new ListRow(app is null ? null : PersonParts.Picture(app), new Say(had ? "persons.wants_role" : "persons.wants", ("name", r.Person), ("app", r.AppName)), new PersonParts.When(r.At),
            new RowEnd(
                new PostButton("/persons", "persons.allow") { Kind = ButtonKind.Primary, IconName = Ic.Check, Fields = Fields(Allow), Confirms = ApproveAppRequest.Purpose },
                new PostButton("/persons", "persons.refuse") { Kind = ButtonKind.Outline, IconName = Ic.X, Fields = Fields(Refuse) }));
    }

    public override void Define(PageBody page)
    {
        page.Title("persons.title").Action(new LinkButton("/persons/invite", "persons.invite", ButtonKind.Primary) { IconName = Ic.Plus, Dialog = true });
        if (_done is { } done)
            page.Add(new Toast(new Say(done.Key, ("name", done.Person), ("app", done.App)), done.Undo.Length == 0 ? null : new HintAction(done.Undo, "persons.undo", Post: true)));
        if (_access.Requests.Count > 0)
            page.Add(new Card("persons.requests", new RowList([.. _access.Requests.Select(Request)])) { Flush = true });
        Choice[] states = [new(All, "persons.filter.any"), .. States.Select(x => new Choice(x, x == "waiting" ? "persons.filter.waiting" : "people.state." + x))];
        Choice[] apps = [new(All, "persons.filter.any"), .. _access.Apps.Select(a => new Choice(a.Id.ToString("D"), "", Text: a.Name))];
        page.Add(new FilterBar("persons.title", "/persons", [FilterItem.Select("state", "persons.filter.state", states, _state, All), FilterItem.Select("app_id", "persons.filter.app", apps, _app, All)])
        {
            SearchValue = _search, SearchPlaceholderKey = "persons.search",
        });
        page.Add(new Table<PersonListed>(_people, Columns, "persons.none") { LabelKey = "persons.title", Explorer = true, Empty = new EmptyState(Ic.User, "persons.none") });
    }
}

/// <summary>The "Undo" of an answer to a request: the press of the toast posts here. The owner alone.</summary>
[Budget(Calls = 3, Trips = 10)]
[Page("/persons/undo/{app:guid}/{user:guid}/{what}", HubPermissions.Centre, PostOnly = true, MaxBody = 4096)]
public sealed class PersonsUndoPage(ReopenAppRequest reopen) : Page
{
    public override ValueTask Load(PageContext c) => ValueTask.CompletedTask;

    public override async ValueTask<PageResult> Post(PageContext c, FormData form)
    {
        var what = c.Route("what");
        if (what is not ("allow" or "refuse")) return PageResult.Fail(Error.NotFound());
        var done = await c.Run(reopen, new ReopenRequest(c.RouteGuid("app") ?? Guid.Empty, c.RouteGuid("user") ?? Guid.Empty, what == "allow"));
        return done.Ok ? PageResult.Redirect("/persons", "persons.undone") : PageResult.Fail(done.Error!);
    }

    public override void Define(PageBody page) => page.Title("persons.title");
}

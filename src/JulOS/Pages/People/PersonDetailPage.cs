using Base.Accounts;
using Base.Core;
using Base.Service;
using Base.Ui;
using Base.Web.Notifications;
using JulOS.Access;
using JulOS.Desktop;
using JulOS.Hub;

namespace JulOS.People;

/// <summary>
/// One person (the owner of the centre): which apps they may use (a switch per app that saves at once, and the role where the app has several), their devices, how they sign in and what the owner can do with them. From 1280 px the list of people stands beside it.
/// Block, unblock, delete, history, the role in JulOS and a new invitation link are the base's own dialogs and pages; they come back here.
/// </summary>
// Budget: a visit is three reads (the list beside it, the person, what JulOS knows). A post is one write (the role: with the history line and the queued logouts, or the devices) and, when it fails, the visit again.
[Budget(Calls = 3, Trips = 18)]
[Page("/persons/{id:guid}", HubPermissions.Centre, MaxBody = 4096)]
public sealed class PersonDetailPage(ReadPersonAccess access, ListPeople list, ReadPerson read, SetAppRole setRole, EndPersonDevices endDevices, TextCatalog texts, Notifier notifier) : Page
{
    private PersonAccess _access = default!;
    private PersonListed _person = default!;
    private IReadOnlyList<PersonListed> _people = [];
    private Guid _here;
    private bool _self;
    private string _lang = "en";

    private string Words(string key) => PersonParts.Words(texts, _lang, key);

    /// <summary>The part of the page a post swaps in place, so the person stays where they were.</summary>
    private const string Part = "person";

    private static Guid IdOf(PageContext c) => c.RouteGuid("id") ?? Guid.Empty;

    public override async ValueTask Load(PageContext c)
    {
        var id = IdOf(c);
        var a = await c.Run(access, id);
        if (!a.Ok) { c.Fail(a.Error!); return; }
        _access = a.Value;
        var p = await c.Run(read, id);
        if (!p.Ok) { c.Fail(p.Error!); return; }
        _person = p.Value;
        var people = await c.Run(list, new PeopleQuery(null, 200));
        if (!people.Ok) { c.Fail(people.Error!); return; }
        _people = [.. people.Value.Items.OrderByDescending(x => x.Person.Id == _access.Owner)];          // the order of the list: the owner first
        _here = c.Caller!.SessionId;
        _self = c.Caller.UserId == id;
        _lang = c.Caller.Language ?? "en";
    }

    public override async ValueTask<PageResult> Post(PageContext c, FormData form)
    {
        var id = IdOf(c);
        var back = $"/persons/{id:D}";
        var lang = c.Caller!.Language ?? "en";
        // a refusal comes back as the page as it is (the switch shows the truth) with words that say why
        PageResult Done(Error? error, string hint) => error is null ? PageResult.Redirect(back, hint)
            : error.Kind is ErrorKind.Forbidden or ErrorKind.Unauthorized or ErrorKind.NotFound ? PageResult.Fail(error)
            : PageResult.Redirect(back, texts.For(lang).Has("err." + error.Code) ? "err." + error.Code : "persons.failed");
        switch (form.Get("do"))
        {
            case "app":
                if (!Guid.TryParse(form.Get("app"), out var app)) return PageResult.Fail(Error.NotFound());
                // the switch is the whole answer: off takes the role away; on gives the chosen role, else the app's default
                if (form.Get("on") != "1") return PageResult.Redirect(PersonAppOffPage.Address(id, app));          // taking access away ends keys and links for good: it asks first, and says what ends
                var role = form.Get("role") is { Length: > 0 } chosen ? chosen : form.Get("default");
                var set = await c.Run(setRole, new AppRoleInput(app, id, role));
                if (set.Ok) await RequestNoticeWorker.ResolveAsync(notifier, c.Caller.UserId, app, id, c.Ct);          // a role given answers a waiting request
                return Done(set.Error, "persons.saved");
            case "end":
                if (!Guid.TryParse(form.Get("session"), out var session)) return PageResult.Fail(Error.NotFound());
                var one = await c.Run(endDevices, new SignOutDevices(id, session));
                return Done(one.Error, "persons.signed_out");
            case "endall":
                var all = await c.Run(endDevices, new SignOutDevices(id, null));
                return Done(all.Error, "persons.signed_out");
            default:
                return PageResult.Fail(Error.NotFound());
        }
    }

    private bool IsOwner => _person.Person.Id == _access.Owner;

    /// <summary>
    /// The apps. The owner may use all of them: one line instead of a tile each. An active person has a tile per app with its switch; anybody else (blocked, invited, waiting) only the apps they have, or were invited to.
    /// </summary>
    private IComponent Apps()
    {
        var p = _person.Person;
        if (IsOwner) return new Card("persons.apps", new Muted("persons.owner_note"));
        var active = p.State == PersonState.Active;
        var roles = p.State == PersonState.Invited ? _access.Invited : _access.Roles;
        var shelf = new List<ShelfApp>();
        foreach (var app in _access.Apps)
        {
            var role = roles.FirstOrDefault(r => r.AppId == app.Id)?.Role;
            if (!active && role is null) continue;
            shelf.Add(new ShelfApp(app.Name, $"/centre/apps/{app.Id:D}")
            {
                ImageHref = FamilyPictures.For(null, app.Address),
                Rounded = true,
                Line = role is null ? Words("persons.no_access") : PersonParts.RoleWords(texts, _lang, app.Roles, role),
                Action = active ? Switch(app, role) : null,
            });
        }
        var note = active ? "persons.apps_now" : p.State == PersonState.Invited ? "persons.apps_invited" : "persons.apps_off";
        return shelf.Count == 0 ? new Card("persons.apps", new Muted(note), new Muted("persons.no_apps")) : new AppShelf(Words("persons.apps"), shelf) { Note = Words(note) };
    }

    /// <summary>
    /// One app's form: the role where the app has more than one, and the switch (its words are for a screen reader: the tile says which app). It saves at once and swaps the person's part of the page in place (without script: its own button).
    /// The press is the confirmation of the role step (AUTH-15, decision 465); switching OFF leads to the question first (<see cref="PersonAppOffPage"/>).
    /// </summary>
    private Form Switch(PersonApp app, string? role)
    {
        var parts = new List<IComponent> { new HiddenField("do", "app"), new HiddenField("app", app.Id.ToString("D")), new HiddenField("default", app.DefaultRole) };
        if (role is not null && app.Roles.Count > 1)
            parts.Add(new FormSelect("role", "persons.role_in", Form, [.. app.Roles.Select(r => new Choice(r, "", Text: PersonParts.RoleWords(texts, _lang, app.Roles, r)))], role) { Id = "role-" + app.Id.ToString("N"), HideLabel = true });
        parts.Add(new FormSwitch("on", "persons.switch", Form, start: role is not null) { Words = [("app", app.Name)], HideLabel = true });
        return new Form($"/persons/{_person.Person.Id:D}", [.. parts]) { Id = "app-" + app.Id.ToString("N"), Autosave = true, SwapParts = [Part], Confirms = SetAppRole.Purpose, Layout = "cluster end" };
    }

    private IComponent Devices()
    {
        if (_access.Devices.Count == 0) return new Muted("persons.no_devices");
        var rows = _access.Devices.Select(d => (IComponent)new ListRow(new Lead(d.UserAgent is { } ua && ua.Contains("Mobile", StringComparison.Ordinal) ? Ic.Phone : Ic.Monitor), new DeviceWords(d.UserAgent), new DeviceFacts(d),
            d.Id == _here ? Badge.OfText("persons.this_device", BadgeKind.Info) : SignOutKey("persons.sign_out", new HiddenField("do", "end"), new HiddenField("session", d.Id.ToString("D")))));
        var parts = new List<IComponent> { new RowList([.. rows]) };
        if (_access.Devices.Count(d => d.Id != _here) > 1)
            parts.Add(SignOutKey("persons.sign_out_all", new HiddenField("do", "endall")));
        return new El(Tag.Div, [.. parts]).Class("stack");
    }

    /// <summary>A key that signs out and swaps the page's part in place.</summary>
    private Form SignOutKey(string labelKey, params IComponent[] fields) =>
        new($"/persons/{_person.Person.Id:D}", [.. fields, new Button(labelKey, ButtonKind.Outline) { IconName = Ic.Logout }]) { SwapParts = [Part], Layout = "cluster" };

    private IComponent SignIn()
    {
        var p = _person.Person;
        var parts = new List<IComponent> { new SignInLine(_access.SignIn) };
        if (p.State == PersonState.Invited)
        {
            parts.Add(new Muted(new InviteEnd(_person.InviteUntil)));
            parts.Add(new El(Tag.Div, new LinkButton($"/people/{p.Id}/invite", "persons.new_link", ButtonKind.Outline) { IconName = Ic.Refresh, Dialog = true }).Class("cluster"));
        }
        return new El(Tag.Div, [.. parts]).Class("stack");
    }

    /// <summary>What the owner can do with the person, in the head card: keys on a wide card, one "⋮" on a phone. Each leads to the base's own dialog, which asks before it does anything.</summary>
    private FitActions Actions()
    {
        var p = _person.Person;
        var id = p.Id;
        var actions = new List<FitAction>();
        if (p.State == PersonState.Pending)
        {
            actions.Add(new($"/people/{id}/approve", "people.approve", Ic.Check, Dialog: true, Primary: true));
            actions.Add(new($"/people/{id}/refuse", "people.refuse", Ic.X, Dialog: true));
        }
        if (!_self && p.State == PersonState.Active) actions.Add(new($"/people/{id}/block", "people.block", Ic.Lock, Dialog: true));
        if (!_self && p.State == PersonState.Blocked) actions.Add(new($"/people/{id}/unblock", "people.unblock", Ic.Check, Dialog: true));
        actions.Add(new($"/persons/{id}/history", "people.history", Ic.Clock, Dialog: true));
        if (!p.ViaHub && !p.ViaOidc && !_self) actions.Add(new($"/people/{id}/role", "people.change_role", Ic.Edit, Dialog: true));
        if (!_self && !p.ViaOidc) actions.Add(new($"/people/{id}/delete", "common.delete", Ic.Trash, Dialog: true, Danger: true));
        return new FitActions("persons.actions", [.. actions]);
    }

    public override void Define(PageBody page)
    {
        var p = _person.Person;
        page.TitleOf(p.Name).Back("/persons");
        var head = new Card(null, new RowList(new ListRow(new Avatar(p.Name) { Size = AvatarSize.Head }, new Text(p.Name), new PersonParts.Line(_person, _access.Owner), new PersonParts.StateTag(p.State))), Actions());
        var entry = new SwapPart(Part, new El(Tag.Div, head, Apps(), new Card("persons.devices", Devices()), new Card("persons.signin", SignIn())).Class("stack"));
        var rows = _people.Select(x => new SplitRow(x.Person.Id.ToString("N"), $"/persons/{x.Person.Id:D}", x.Person.Name, "")
        {
            Lead = new Avatar(x.Person.Name),
            Line = Words("people.state." + x.Person.State),
            Current = x.Person.Id == p.Id,
        });
        page.Add(new SplitView(new SplitPane(new SplitList("/persons", "persons.title", rows)) { TitleKey = "persons.title" }, new SplitPane(entry) { Title = p.Name }));
    }

    private sealed class DeviceWords(string? userAgent) : IComponent
    {
        public void Write(ref Html h)
        {
            var (browser, os) = DeviceLabels.Parse(userAgent);
            if (browser.Length > 0 && os.Length > 0) h.T("devices.on", ("browser", browser), ("os", os));
            else if (browser.Length > 0 || os.Length > 0) h.Text(browser.Length > 0 ? browser : os);
            else h.T("devices.unknown");
        }
    }

    private sealed class DeviceFacts(PersonDevice d) : IComponent
    {
        public void Write(ref Html h)
        {
            if (DevicePlace.Key(d.Ip) is { } place) { h.T(place); h.Text(" · "); }
            h.Stamp(d.LastSeen);
        }
    }

    private sealed class SignInLine(SignInFacts f) : IComponent
    {
        public void Write(ref Html h)
        {
            var any = false;
            void Say(ref Html h, string key) { if (any) h.Text(" · "); any = true; h.T(key); }
            if (f.Outside) Say(ref h, "persons.signin.outside");
            if (f.Password) Say(ref h, "persons.signin.password");
            if (f.Passkeys > 0) Say(ref h, "persons.signin.passkey");
            if (f.Authenticator) Say(ref h, "persons.signin.authenticator");
            if (!any) h.T("persons.signin.none");
        }
    }

    private sealed class InviteEnd(DateTimeOffset? until) : IComponent
    {
        public void Write(ref Html h)
        {
            if (until is { } at) h.T("people.invite_until", ("date", h.StampText(at))); else h.T("people.invite_expired");
        }
    }
}

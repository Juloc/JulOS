using Base.Accounts;
using Base.Core;
using Base.Service;
using Base.Ui;
using JulOS.Desktop;
using JulOS.Hub;

namespace JulOS.People;

/// <summary>
/// One person (the owner of the centre): which apps they may use (a switch per app that saves at once, and the role where the app has several), their devices, how they sign in and what the owner can do with them. From 1280 px the list of people stands beside it.
/// Block, unblock, delete, history, the role in JulOS and a new invitation link are the base's own dialogs and pages; they come back here.
/// </summary>
// Budget: a visit is three reads (the list beside it, the person, what JulOS knows). A post is one write (the role: with the history line and the queued logouts, or the devices) and, when it fails, the visit again.
[Budget(Calls = 3, Trips = 14)]
[Page("/persons/{id:guid}", HubPermissions.Centre, MaxBody = 4096)]
public sealed class PersonDetailPage(ReadPersonAccess access, ListPeople list, ReadPerson read, SetAppRole setRole, EndPersonDevices endDevices, TextCatalog texts) : Page
{
    private PersonAccess _access = default!;
    private PersonListed _person = default!;
    private IReadOnlyList<PersonListed> _people = [];
    private Guid _here;
    private bool _self;
    private string _lang = "en";

    /// <summary>A text as plain words, for the parts that take words (the shelf of apps); the writer encodes them again.</summary>
    private string Words(string key) => System.Net.WebUtility.HtmlDecode(System.Text.Encoding.UTF8.GetString(texts.For(_lang).Get(key)));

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
        _people = people.Value.Items;
        _here = c.Caller!.SessionId;
        _self = c.Caller.UserId == id;
        _lang = c.Caller.Language ?? "en";
    }

    public override async ValueTask<PageResult> Post(PageContext c, FormData form)
    {
        var id = IdOf(c);
        var back = $"/persons/{id:D}";
        switch (form.Get("do"))
        {
            case "app":
                if (!Guid.TryParse(form.Get("app"), out var app)) return PageResult.Fail(Error.NotFound());
                // the switch is the whole answer: off takes the role away; on gives the chosen role, else the app's default
                var role = form.Get("on") == "1" ? form.Get("role") is { Length: > 0 } chosen ? chosen : form.Get("default") : null;
                var set = await c.Run(setRole, new AppRoleInput(app, id, role));
                return set.Ok ? PageResult.Redirect(back, "persons.saved") : PageResult.Again(set.Error!);
            case "end":
                if (!Guid.TryParse(form.Get("session"), out var session)) return PageResult.Fail(Error.NotFound());
                var one = await c.Run(endDevices, new SignOutDevices(id, session));
                return one.Ok ? PageResult.Redirect(back, "persons.signed_out") : PageResult.Again(one.Error!);
            case "endall":
                var all = await c.Run(endDevices, new SignOutDevices(id, null));
                return all.Ok ? PageResult.Redirect(back, "persons.signed_out") : PageResult.Again(all.Error!);
            default:
                return PageResult.Fail(Error.NotFound());
        }
    }

    private bool IsOwner => _person.Person.Id == _access.Owner;

    private IComponent Apps()
    {
        var p = _person.Person;
        var active = p.State == PersonState.Active;
        var roles = p.State == PersonState.Invited ? _access.Invited : _access.Roles;
        var shelf = new List<ShelfApp>();
        foreach (var app in _access.Apps)
        {
            var role = roles.FirstOrDefault(r => r.AppId == app.Id)?.Role;
            shelf.Add(new ShelfApp(app.Name, $"/centre/apps/{app.Id:D}")
            {
                ImageHref = FamilyPictures.For(null, app.Address),
                Rounded = true,
                Line = IsOwner ? Words("persons.all") : role ?? Words("persons.no_access"),
                Action = !IsOwner && active ? Switch(app, role) : null,
            });
        }
        var note = IsOwner ? "persons.owner_note" : active ? "persons.apps_now" : p.State == PersonState.Invited ? "persons.apps_invited" : "persons.apps_off";
        return new AppShelf(Words("persons.apps"), shelf) { Note = Words(note) };
    }

    /// <summary>One app's form: the switch, and the role where the app has more than one. It saves at once (without script: its own button). The press is the confirmation of the role step (AUTH-15, decision 465).</summary>
    private Form Switch(PersonApp app, string? role)
    {
        var id = "app-" + app.Id.ToString("N");
        var parts = new List<IComponent>
        {
            new HiddenField("do", "app"),
            new HiddenField("app", app.Id.ToString("D")),
            new HiddenField("default", app.DefaultRole),
            new FormSwitch("on", "persons.switch", Form, start: role is not null),
        };
        if (role is not null && app.Roles.Count > 1)
            parts.Add(new FormSelect("role", "persons.role_in", Form, [.. app.Roles.Select(r => new Choice(r, "", Text: r))], role) { Id = "role-" + app.Id.ToString("N") });
        return new Form($"/persons/{_person.Person.Id:D}", [.. parts]) { Id = id, Autosave = true, Reload = "on role", Confirms = SetAppRole.Purpose };
    }

    private IComponent Devices()
    {
        if (_access.Devices.Count == 0) return new Muted("persons.no_devices");
        var rows = _access.Devices.Select(d => (IComponent)new ListRow(new Lead(d.UserAgent is { } ua && ua.Contains("Mobile", StringComparison.Ordinal) ? Ic.Phone : Ic.Monitor), new DeviceWords(d.UserAgent), new DeviceFacts(d),
            d.Id == _here ? Badge.OfText("persons.this_device", BadgeKind.Info) : new PostButton($"/persons/{_person.Person.Id:D}", "persons.sign_out") { Kind = ButtonKind.Outline, IconName = Ic.Logout, Fields = [("do", "end"), ("session", d.Id.ToString("D"))] }));
        var parts = new List<IComponent> { new RowList([.. rows]) };
        if (_access.Devices.Count(d => d.Id != _here) > 1)
            parts.Add(new PostButton($"/persons/{_person.Person.Id:D}", "persons.sign_out_all") { Kind = ButtonKind.Outline, Mini = false, IconName = Ic.Logout, Fields = [("do", "endall")] });
        return new El(Tag.Div, [.. parts]).Class("stack");
    }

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

    private IComponent Actions()
    {
        var p = _person.Person;
        var id = p.Id;
        var actions = new List<IComponent>();
        if (p.State == PersonState.Pending)
        {
            actions.Add(new LinkButton($"/people/{id}/approve", "people.approve", ButtonKind.Primary) { IconName = Ic.Check, Dialog = true });
            actions.Add(new LinkButton($"/people/{id}/refuse", "people.refuse", ButtonKind.Outline) { IconName = Ic.X, Dialog = true });
        }
        if (!p.ViaHub && !p.ViaOidc && !_self) actions.Add(new LinkButton($"/people/{id}/role", "people.change_role", ButtonKind.Outline) { IconName = Ic.Edit, Dialog = true });
        if (!_self && p.State == PersonState.Active) actions.Add(new LinkButton($"/people/{id}/block", "people.block", ButtonKind.Outline) { IconName = Ic.Lock, Dialog = true });
        if (!_self && p.State == PersonState.Blocked) actions.Add(new LinkButton($"/people/{id}/unblock", "people.unblock", ButtonKind.Outline) { IconName = Ic.Check, Dialog = true });
        actions.Add(new LinkButton($"/people/{id}/history", "people.history", ButtonKind.Outline) { IconName = Ic.Clock });
        if (!_self && !p.ViaOidc) actions.Add(new LinkButton($"/people/{id}/delete", "common.delete", ButtonKind.QuietDanger) { IconName = Ic.Trash, Dialog = true });
        return new El(Tag.Div, [.. actions]).Class("cluster");
    }

    public override void Define(PageBody page)
    {
        var p = _person.Person;
        page.TitleOf(p.Name).Back("/persons");
        var head = new Card(null, new RowList(new ListRow(new Avatar(p.Name) { Size = AvatarSize.Head }, new Text(p.Name), new PersonParts.Line(_person, _access.Owner), new PersonParts.StateTag(p.State)))) { Flush = true };
        var entry = new El(Tag.Div, head, Apps(), new Card("persons.devices", Devices()), new Card("persons.signin", SignIn()), Actions()).Class("stack");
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

using Base.Core;
using Base.Service;
using Base.Ui;
using JulOS.Access;

namespace JulOS.People;

/// <summary>
/// "Invite a person", a dialog over the list (decision 28): a name and a switch for each app, then the link in the same dialog, shown ONCE, with Copy. The owner may tick every app; anybody else only the apps that let members invite and where they have a role,
/// and a tick gives that app's default role. A person who may invite to no app gets a 404. Every wrong field stands at its field and keeps what was entered. The role can be changed on the person's page afterwards.
/// </summary>
// Budget: the invitation is made by the base's logic of the people on its own connections (a person, a link, the history) and ours (the choices, the rows of the invitation, the history), PERF-02; the trips are the writes of a post, a visit asks one service.
[Budget(Calls = 3, Trips = 20)]
[Page("/persons/invite", Permissions.Session, MaxBody = 8192)]
public sealed class PersonInvitePage(ReadInviteChoices read, InviteByOwner byOwner, InviteByMember byMember) : Page
{
    private InviteChoices _choices = new(false, []);
    private InviteMade? _made;
    private string _link = "";

    private const string AppField = "app.";

    public override async ValueTask Load(PageContext c)
    {
        var result = await c.Run(read, default);
        if (!result.Ok) { c.Fail(result.Error!); return; }
        if (result.Value.Apps.Count == 0) { c.Fail(Error.NotFound()); return; }
        _choices = result.Value;
    }

    public override async ValueTask<PageResult> Post(PageContext c, FormData form)
    {
        var choices = await c.Run(read, default);
        if (!choices.Ok) return PageResult.Fail(choices.Error!);
        if (choices.Value.Apps.Count == 0) return PageResult.Fail(Error.NotFound());
        _choices = choices.Value;
        // a switch says "1" (the app's default role); a post that names a role says that one, and the service decides whether the caller may give it
        var roles = _choices.Apps.Select(a => (a.AppId, Value: form.Get(AppField + a.AppId.ToString("N")), a.Default)).Where(x => x.Value is { Length: > 0 }).Select(x => (x.AppId, x.Value == "1" ? x.Default : x.Value!)).ToList();
        var input = new InviteInput(form.Get("name"), roles);
        var made = _choices.Owner ? await c.Run(byOwner, input) : await c.Run(byMember, input);
        if (!made.Ok) return PageResult.Again(made.Error!);
        _made = made.Value;
        _link = c.Origin + "/invite/" + made.Value.Token;
        return PageResult.Render();
    }

    public override void Define(PageBody page)
    {
        var back = _choices.Owner ? "/persons" : "/";
        page.Title("persons.invite");
        if (_made is { } made)
        {
            page.AddDialog(new DialogCard("persons.invite_made", back,
                [new Muted(new SayAt("persons.invite_link_text", "date", made.ExpiresAt, ("name", made.Name))), new CopyText(_link)],
                [], [new LinkButton(_choices.Owner ? $"/persons/{made.PersonId:D}" : "/", "persons.done", ButtonKind.Primary) { IconName = Ic.Check }]));
            return;
        }
        const string id = "invite-form";
        var apps = _choices.Apps.Select(app => (IComponent)new El(Tag.Div, PersonParts.Picture(app.Name, app.Address),
            new El(Tag.Div, new FormSwitch(AppField + app.AppId.ToString("N"), "persons.app_label", Form) { Words = [("app", app.Name)] }).Class("grow")).Class("line")).ToArray();
        // two columns when the dialog is wide, so many apps need little scrolling; one column on a phone
        var half = (apps.Length + 1) / 2;
        var fields = new List<IComponent>
        {
            new FormControl("name", "persons.name", Form, maxLength: 100).Hint("people.name_hint").Hints("off").Raw().Required().Autofocus(),
            new El(Tag.Strong, new T("persons.which_apps")),
            new DialogCols(apps[..half], apps[half..]),
            new Muted("persons.change_later"),
        };
        page.AddDialog(new DialogCard("persons.invite", back,
            [new ProblemNotice(Form.Problem), new Form("/persons/invite", [.. fields]) { Id = id, Confirms = InviteByOwner.Purpose }],
            [], [new LinkButton(back, "common.cancel", ButtonKind.Quiet) { IconName = Ic.X }, new Button("persons.make_link") { FormId = id, IconName = Ic.Link }], 'l'));
    }
}

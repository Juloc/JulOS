using Base.Core;
using Base.Service;
using Base.Ui;

namespace JulOS.Access;

/// <summary>
/// Invites a person to one or more apps (decision 28). Everybody who is signed in may open it, but the page has nothing to show a person who may invite to no app: for them a visit and a post are a 404 (the page does not tell that it exists). The owner chooses a role for each app
/// (or none); anybody else sees the apps that let members invite and where they have a role, and may give the one role of the app that people get who come in that way. The answer to the post is the page that shows the link ONCE, the way the base shows the link of an
/// administrator's invitation: it is the answer, never a visit or a redirect. The owner's post asks for a proof first (AUTH-15). Every wrong field is named at once.
/// </summary>
// Budget: the invitation is made by the base's logic of the people on its own connections (a person, a link, the history) and ours (the choices, the rows of the invitation, the history), PERF-02; the trips are the writes of a post, a visit asks one service.
[Budget(Calls = 3, Trips = 20)]
[Page("/invite", Permissions.Session, MaxBody = 8192)]
public sealed class InvitePage(ReadInviteChoices read, InviteByOwner byOwner, InviteByMember byMember) : Page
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
        var roles = new List<(Guid AppId, string Role)>();
        foreach (var app in _choices.Apps)
            if (form.Get(AppField + app.AppId.ToString("N")) is { Length: > 0 } role) roles.Add((app.AppId, role));
        var input = new InviteInput(form.Get("name"), roles);
        var made = _choices.Owner ? await c.Run(byOwner, input) : await c.Run(byMember, input);
        if (!made.Ok) return PageResult.Again(made.Error!);
        _made = made.Value;
        _link = c.Origin + "/invite/" + made.Value.Token;
        return PageResult.Render();
    }

    public override void Define(PageBody page)
    {
        page.Title("access.invite_title");
        if (_made is { } made)
        {
            page.AddDialog(new DialogCard("access.invite_made", "/",
                [new Muted(new SayAt("access.invite_link_text", "date", made.ExpiresAt, ("name", made.Name))), new CopyText(_link)],
                [], [new LinkButton("/", "centre.done", ButtonKind.Primary) { IconName = Ic.Check }]));
            return;
        }
        const string id = "invite-form";
        var fields = new List<IComponent> { new FormControl("name", "people.name", Form, maxLength: 100).Hints("off").Raw().Required().Autofocus() };
        foreach (var app in _choices.Apps)
        {
            var choices = new[] { new Choice("", "access.invite_none") }.Concat(app.Roles.Select(r => new Choice(r, "", Text: r))).ToArray();
            fields.Add(new El(Tag.Div, new El(Tag.Strong, new Text(app.Name)), new FormSelect(AppField + app.AppId.ToString("N"), "centre.col.role", Form, choices, "")).Class("stack"));
        }
        page.AddDialog(new DialogCard("access.invite_title", "/",
            [
                new ProblemNotice(Form.Problem),
                new Muted(_choices.Owner ? "access.invite_text_owner" : "access.invite_text_member"),
                new Form("/invite", [.. fields]) { Id = id },
            ],
            [], [new LinkButton("/", "common.cancel", ButtonKind.Quiet) { IconName = Ic.X }, new Button("access.invite_go") { FormId = id, IconName = Ic.Plus }]));
    }
}

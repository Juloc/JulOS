using Base.Accounts;
using Base.Core;
using Base.Service;
using Base.Ui;
using Base.Web;
using JulOS.Hub;
using JulOS.Setup;

namespace JulOS.Start;

/// <summary>
/// The step "family" of the guided setup, optional (decision 135): a name, and the base's own invitation (<see cref="AddPerson"/>, the same service as <c>/people/new</c>, role "member"): the link is shown ONCE as the answer to the post with the QR code and "copy link"
/// (the base's <see cref="CopyText"/> and <see cref="QrCode"/>). What the person does at the link (a passkey, offered first, or a password; a second protection is optional) is the base's invitation page, so this page only says so: the base has no choice of the way at the time of
/// the invitation (reported). The step is done when there is a second person (active or invited). The owner alone.
/// </summary>
// Budget: the read is one call; the post is the base's invitation (7 trips)
[Budget(Calls = 3, Trips = 8)]
[Page(Address, HubPermissions.Centre, MaxBody = 4096)]
public sealed class FamilyPage(ReadSetupProgress read, AddPerson add) : Page
{
    public const string Address = "/start/family", Role = "member";
    private const string Key = SetupSteps.Family;

    private SetupProgress _progress = new(false, false, false, false);
    private PersonCreated? _made;
    private string _link = "";

    public override async ValueTask Load(PageContext c)
    {
        var result = await c.Run(read, default);
        if (!result.Ok) { c.Fail(result.Error!); return; }
        _progress = result.Value;
    }

    public override async ValueTask<PageResult> Post(PageContext c, FormData form)
    {
        // the owner of the centre alone: another administrator may add people in the base, but not here (the same owner-checked read the page's visit makes, before anything is written)
        var owner = await c.Run(read, default);
        if (!owner.Ok) return PageResult.Fail(owner.Error!);
        var result = await c.Run(add, new AddPersonInput(form.Get("name").Trim(), Role));
        if (!result.Ok) return PageResult.Again(result.Error!);
        _made = result.Value;
        _link = c.Origin + "/invite/" + result.Value.Invite.Token;
        return PageResult.Render();          // the link is shown here, once: it is the answer to the post and never the answer to a visit
    }

    public override void Define(PageBody page)
    {
        StartParts.Head(page, "start.family.title", "start.family.sub");
        var action = Address + "?" + SetupFrame.Param + "=" + Key;
        if (_made is { } made)
        {
            page.Add(new Card(null, new El(Tag.Div,
                new Notice("ok", new Say("start.family.made", ("name", made.Person.Name))),
                new El(Tag.H3, new T("start.family.link_title")).Class("ct"),
                new El(Tag.P, new SayAt("start.family.link_text", "date", made.Invite.ExpiresAt, ("name", made.Person.Name))).Class("muted"),
                new CopyText(_link),
                new El(Tag.Div, new QrCode(_link, "start.family.qr")).Class("start-qr"),
                new El(Tag.Div,
                    new LinkButton(StartParts.Back(Key), "start.back", ButtonKind.Quiet) { IconName = Ic.Left, Mini = true },
                    new LinkButton(SetupFrame.AfterStep(Key), "start.next", ButtonKind.Primary) { IconName = Ic.Right }).Class("cluster").Class("start-end")).Class("stack")));
            return;
        }
        List<IComponent> body = [new ProblemNotice(Form.Problem), StartParts.Key(Key)];
        if (_progress.Family) body.Add(new Notice("ok", new T("start.family.done")));
        body.Add(new FormControl("name", "start.family.name", Form, ControlKind.Text, 32).Hint("start.family.name_hint").Hints("off").Raw().Required());
        body.Add(new Notice("info", new T("start.family.how_note")));
        body.Add(StartParts.End(Key, new Button("start.family.make", ButtonKind.Primary) { IconName = Ic.Plus }, true));
        page.Add(new Card(null, new Form(action, [.. body]) { Id = "start-family" }));
    }
}

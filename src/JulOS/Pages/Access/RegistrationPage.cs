using Base.Service;
using Base.Ui;
using JulOS.Hub;

namespace JulOS.Access;

/// <summary>
/// How people come into an app (decision 28): the four modes as tiles (the owner's decisions of 7 December 2026) and the default role of a person who comes in by themselves or by a member's invitation. The owner alone; every wrong field is named at once (FORM-02).
/// The post asks "Really?" on the same page (AUTH-15, decision 762: opening an app is giving access); the press runs it.
/// </summary>
[Page("/centre/apps/{id:guid}/registration", HubPermissions.Centre, MaxBody = 4096)]
public sealed class RegistrationPage(ReadApp read, SetAppRegistration set) : Page
{
    private AppView _app = default!;

    private static Guid IdOf(PageContext c) => c.RouteGuid("id") ?? Guid.Empty;

    public override async ValueTask Load(PageContext c)
    {
        var result = await c.Run(read, IdOf(c));
        if (!result.Ok) { c.Fail(result.Error!); return; }
        _app = result.Value.Shown;
    }

    public override async ValueTask<PageResult> Post(PageContext c, FormData form)
    {
        var id = IdOf(c);
        var result = await c.Run(set, new RegistrationInput(id, form.Get("mode"), form.Get("default_role")));
        return result.Ok ? PageResult.Redirect($"/centre/apps/{id}", "access.saved") : PageResult.Again(result.Error!);
    }

    public override void Define(PageBody page)
    {
        const string id = "app-registration-form";
        var lowest = RegistrationModes.DefaultRole(_app.Roles, null);
        var roles = new[] { new Choice("", "", Text: lowest is null ? "-" : lowest) }.Concat(_app.Roles.Where(r => !RegistrationModes.IsAdmin(r)).Select(r => new Choice(r, "", Text: r))).ToArray();
        page.Title("access.title").AddDialog(new DialogCard("access.title", $"/centre/apps/{_app.Id}",
            [
                new ProblemNotice(Form.Problem),
                new Muted(new Say("access.text", ("app", _app.Name))),
                new Form($"/centre/apps/{_app.Id}/registration",
                    new ChoiceTiles("mode", "access.mode", Form,
                    [
                        new("invite", "access.mode.invite", "access.mode.invite_line"), new("members", "access.mode.members", "access.mode.members_line"),
                        new("approval", "access.mode.approval", "access.mode.approval_line"), new("open", "access.mode.open", "access.mode.open_line"),
                    ], _app.Registration),
                    new FormSelect("default_role", "access.default_role", Form, roles, _app.DefaultRole ?? "")) { Id = id },
                new Muted("access.default_role_hint"),
            ],
            [], [new LinkButton($"/centre/apps/{_app.Id}", "common.cancel", ButtonKind.Quiet) { IconName = Ic.X }, new Button("common.save") { FormId = id, IconName = Ic.Check }]));
    }
}

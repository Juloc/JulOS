using Base.Core;
using Base.Service;
using Base.Ui;

namespace JulOS.Hub;

/// <summary>
/// The question before a new secret is made for an app (DIALOG-01): the old secret stops at once and the app must be given the new one. The post makes it (a dangerous step, AUTH-15: "Really?" on the same page, the press runs it) and answers with the page
/// that shows it ONCE, never to a visit and never after a redirect. The owner of the centre alone; a visit of anybody else is a 403 (the read of the app refuses first).
/// </summary>
[Page("/centre/apps/{id:guid}/secret", HubPermissions.Centre, MaxBody = 4096)]
public sealed class AppSecretPage(ReadApp read, NewAppSecret make) : Page
{
    private AppView _app = default!;
    private AppSecret? _made;

    private static Guid IdOf(PageContext c) => c.RouteGuid("id") ?? Guid.Empty;

    public override async ValueTask Load(PageContext c)
    {
        var result = await c.Run(read, IdOf(c));
        if (!result.Ok) { c.Fail(result.Error!); return; }
        _app = result.Value.Shown;
    }

    public override async ValueTask<PageResult> Post(PageContext c, FormData form)
    {
        var result = await c.Run(make, IdOf(c));
        if (!result.Ok) return PageResult.Again(result.Error!);
        _made = result.Value;
        return PageResult.Render();
    }

    public override void Define(PageBody page)
    {
        if (_made is { } made) { page.Title("centre.secret_made").AddDialog(new SecretDialog("centre.secret_made", made.Name, made.ClientId, made.Secret, $"/centre/apps/{made.Id}")); return; }
        page.Title("centre.new_secret").AddDialog(new ConfirmDialog("centre.new_secret",
            [new Muted(new El(Tag.Strong, new Text(_app.Name))), new Muted("centre.new_secret_text")],
            "centre.new_secret_go", $"/centre/apps/{_app.Id}/secret", $"/centre/apps/{_app.Id}", danger: false, icon: Ic.Key, problem: Form.Problem));
    }
}

/// <summary>The question before an app is blocked or let in again. A blocked app gets no code and no token, and its running sessions end; unblocking changes nothing but that. One page class each (a page is one route), the same body here.</summary>
public abstract class AppEnabledPage(ReadApp read, SetAppEnabled set, bool enable) : Page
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
        var result = await c.Run(set, new AppEnabled(id, enable));
        return result.Ok ? PageResult.Redirect($"/centre/apps/{id}", enable ? "centre.unblocked" : "centre.blocked") : PageResult.Again(result.Error!);
    }

    public override void Define(PageBody page)
    {
        var title = enable ? "centre.unblock" : "centre.block";
        page.Title(title).AddDialog(new ConfirmDialog(title,
            [new Muted(new El(Tag.Strong, new Text(_app.Name))), new Muted(enable ? "centre.unblock_text" : "centre.block_text")],
            title, $"/centre/apps/{_app.Id}/{(enable ? "unblock" : "block")}", $"/centre/apps/{_app.Id}", danger: !enable, icon: enable ? Ic.Check : Ic.Lock, problem: Form.Problem));
    }
}

[Page("/centre/apps/{id:guid}/block", HubPermissions.Centre, MaxBody = 4096)]
public sealed class AppBlockPage(ReadApp read, SetAppEnabled set) : AppEnabledPage(read, set, false);

[Page("/centre/apps/{id:guid}/unblock", HubPermissions.Centre, MaxBody = 4096)]
public sealed class AppUnblockPage(ReadApp read, SetAppEnabled set) : AppEnabledPage(read, set, true);

/// <summary>The question before an app is removed (DIALOG-01): its roles, codes, tokens and queued logout tokens go with it and it can sign nobody in any more. A dangerous step (AUTH-15). A missing app is a 404 at the visit; one that went meanwhile leads back to the list.</summary>
[Page("/centre/apps/{id:guid}/delete", HubPermissions.Centre, MaxBody = 4096)]
public sealed class AppDeletePage(ReadApp read, DeleteApp delete) : Page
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
        var result = await c.Run(delete, IdOf(c));
        if (result.Ok) return PageResult.Redirect("/centre", "centre.deleted");
        return result.Error!.Code == CentreErrors.AppMissing.Code ? PageResult.Redirect("/centre") : PageResult.Again(result.Error);
    }

    public override void Define(PageBody page) =>
        page.Title("centre.delete_title").AddDialog(new ConfirmDialog("centre.delete_title",
            [new Muted(new El(Tag.Strong, new Text(_app.Name))), new Muted("centre.delete_text")],
            "common.delete", $"/centre/apps/{_app.Id}/delete", $"/centre/apps/{_app.Id}", problem: Form.Problem));
}

/// <summary>
/// The role of one person in one app: gives, changes or takes away (no access). The choice is the roles the app offers and "no access". The owner is given nothing (they are admin in every app) and does not get this page; a person who is not active is a 404.
/// The change applies with the next sign-in of the person in the app, whose sessions in it end at once (the logout tokens). A dangerous step (AUTH-15).
/// </summary>
[Budget(Calls = 3, Trips = 12)]
[Page("/centre/apps/{id:guid}/roles/{userId:guid}", HubPermissions.Centre, MaxBody = 4096)]
public sealed class AppRolePage(ReadApp read, SetAppRole set, Base.Web.Notifications.Notifier notifier) : Page
{
    private AppView _app = default!;
    private AppPerson _person = default!;
    private string _role = "";
    private bool _hears;

    private static Guid IdOf(PageContext c) => c.RouteGuid("id") ?? Guid.Empty;

    private static Guid UserOf(PageContext c) => c.RouteGuid("userId") ?? Guid.Empty;

    public override async ValueTask Load(PageContext c)
    {
        var result = await c.Run(read, IdOf(c));
        if (!result.Ok) { c.Fail(result.Error!); return; }
        var user = UserOf(c);
        if (result.Value.People.FirstOrDefault(p => p.Id == user) is not { Owner: false } person) { c.Fail(CentreErrors.PersonMissing); return; }
        _app = result.Value.Shown;
        _hears = result.Value.HearsAccessEnd;
        _person = person;
        _role = result.Value.Assignments.FirstOrDefault(a => a.UserId == user)?.Role ?? "";
    }

    public override async ValueTask<PageResult> Post(PageContext c, FormData form)
    {
        var id = IdOf(c);
        var role = form.Get("role");
        var result = await c.Run(set, new AppRoleInput(id, UserOf(c), string.IsNullOrEmpty(role) ? null : role));
        if (result.Ok && !string.IsNullOrEmpty(role)) await JulOS.Access.RequestNoticeWorker.ResolveAsync(notifier, c.Caller!.UserId, id, UserOf(c), c.Ct);          // a role given answers a waiting request
        return result.Ok ? PageResult.Redirect($"/centre/apps/{id}", "centre.role_saved") : PageResult.Again(result.Error!);
    }

    public override void Define(PageBody page)
    {
        const string id = "app-role-form";
        var choices = new[] { new Choice("", "centre.role_none") }.Concat(_app.Roles.Select(r => new Choice(r, "", Text: r))).ToArray();
        page.Title("centre.role_title").AddDialog(new DialogCard("centre.role_title", $"/centre/apps/{_app.Id}",
            [
                new ProblemNotice(Form.Problem),
                new Muted(new Say("centre.role_of", ("name", _person.Name), ("app", _app.Name))),
                .. _role.Length == 0 ? Array.Empty<IComponent>() : [new Muted(new Say(_hears ? "centre.role_ends" : "centre.role_ends_login", ("app", _app.Name)))],
                new Form($"/centre/apps/{_app.Id}/roles/{_person.Id}", new FormSelect("role", "centre.col.role", Form, choices, _role)) { Id = id },
            ],
            [], [new LinkButton($"/centre/apps/{_app.Id}", "common.cancel", ButtonKind.Quiet) { IconName = Ic.X }, new Button("common.save") { FormId = id, IconName = Ic.Check }], size: 's'));
    }
}

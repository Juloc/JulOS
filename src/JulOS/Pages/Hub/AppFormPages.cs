using Base.Core;
using Base.Service;
using Base.Ui;

namespace JulOS.Hub;

/// <summary>The fields of the form of an app, one list for registering and for changing (FORM-01 to FORM-03): what was typed comes back after a wrong post, and every wrong field is named.</summary>
internal static class AppFields
{
    public const string DefaultRoles = "admin, member, viewer";

    public static AppInput Read(FormData form) => new(form.Get("name"), form.Get("redirect_uris"), form.Get("post_logout_uris"), form.Get("backchannel_uri"), form.Get("roles"), form.Get("backchannel_private") == "1");

    public static IComponent[] Controls(FormState form, AppView? app) =>
    [
        new FormControl("name", "centre.name", form, maxLength: AppRules.MaxName, start: app?.Name ?? "").Hints("off").Required().Autofocus(),
        new FormControl("redirect_uris", "centre.redirects", form, ControlKind.Multiline, 3000, string.Join('\n', app?.RedirectUris ?? [])).Hint("centre.redirects_hint").Hints("off").Raw().Required(),
        new FormControl("post_logout_uris", "centre.post_logout", form, ControlKind.Multiline, 3000, string.Join('\n', app?.PostLogoutUris ?? [])).Hint("centre.post_logout_hint").Hints("off").Raw(),
        new FormControl("backchannel_uri", "centre.backchannel", form, maxLength: 300, start: app?.BackchannelUri ?? "").Hint("centre.backchannel_hint").Hints("off").Raw(),
        new FormSwitch("backchannel_private", "centre.backchannel_private", form, start: app?.BackchannelPrivate ?? false, hintKey: "centre.backchannel_private_hint"),
        new FormControl("roles", "centre.roles", form, maxLength: 500, start: app is null ? DefaultRoles : string.Join(", ", app.Roles)).Hint("centre.roles_hint").Hints("off").Raw().Required(),
    ];
}

/// <summary>
/// Registers an app (step 3c): name, return addresses, addresses after the sign-out, the address for the back-channel logout and the roles the app offers. The post registers it (it asks "Really?" first, AUTH-15, decision 762: the form's own button is the press and the post is run
/// again after it, so "Register" is pressed once) and answers with the page that shows the secret ONCE: it is the answer to the post, never to a visit and never after a redirect, so nothing keeps it. Every wrong field is named at once.
/// </summary>
[Page("/centre/apps/new", HubPermissions.Centre, MaxBody = 16 * 1024)]
public sealed class AppNewPage(ReadCentre gate, RegisterApp register) : Page
{
    private AppRegistered? _made;

    public override async ValueTask Load(PageContext c)
    {
        var result = await c.Run(gate, default);          // the owner alone: a visit of anybody else is a 403 here, not only at the post
        if (!result.Ok) c.Fail(result.Error!);
    }

    public override async ValueTask<PageResult> Post(PageContext c, FormData form)
    {
        var result = await c.Run(register, AppFields.Read(form));
        if (!result.Ok) return PageResult.Again(result.Error!);
        _made = result.Value;
        return PageResult.Render();
    }

    public override void Define(PageBody page)
    {
        page.Title("centre.new_title");
        if (_made is { } made) { page.AddDialog(new SecretDialog("centre.made_title", made.Name, made.ClientId, made.Secret, "/centre/apps/" + made.Id)); return; }
        const string id = "app-new-form";
        page.AddDialog(new DialogCard("centre.new_title", "/centre",
            [new ProblemNotice(Form.Problem), new Form("/centre/apps/new", AppFields.Controls(Form, null)) { Id = id }],
            [], [new LinkButton("/centre", "common.cancel", ButtonKind.Quiet) { IconName = Ic.X }, new Button("centre.make") { FormId = id, IconName = Ic.Plus }]));
    }
}

/// <summary>Changes an app: the same form with what the app has now. The change applies to the next sign-in; people who lose a role the app no longer offers are signed out of it.</summary>
[Page("/centre/apps/{id:guid}/edit", HubPermissions.Centre, MaxBody = 16 * 1024)]
public sealed class AppEditPage(ReadApp read, UpdateApp update) : Page
{
    private AppView _app = default!;

    private static Guid IdOf(PageContext c) => c.RouteGuid("id") ?? Guid.Empty;

    public override async ValueTask Load(PageContext c)
    {
        var result = await c.Run(read, IdOf(c));
        if (!result.Ok) { c.Fail(result.Error!); return; }
        _app = result.Value.App;
    }

    public override async ValueTask<PageResult> Post(PageContext c, FormData form)
    {
        var id = IdOf(c);
        var result = await c.Run(update, new AppChange(id, AppFields.Read(form)));
        return result.Ok ? PageResult.Redirect($"/centre/apps/{id}", "centre.saved") : PageResult.Again(result.Error!);
    }

    public override void Define(PageBody page)
    {
        const string id = "app-edit-form";
        page.Title("centre.edit_title").AddDialog(new DialogCard("centre.edit_title", $"/centre/apps/{_app.Id}",
            [new ProblemNotice(Form.Problem), new Form($"/centre/apps/{_app.Id}/edit", AppFields.Controls(Form, _app)) { Id = id }, new Muted("centre.edit_roles_ends")],
            [], [new LinkButton($"/centre/apps/{_app.Id}", "common.cancel", ButtonKind.Quiet) { IconName = Ic.X }, new Button("common.save") { FormId = id, IconName = Ic.Check }]));
    }
}

/// <summary>The secret of an app, shown ONCE (the way the base shows an access token): the client id too, and a note that only the hash is kept.</summary>
internal sealed class SecretDialog(string titleKey, string name, string clientId, string secret, string doneHref) : IComponent
{
    public void Write(ref Html h) =>
        new DialogCard(titleKey, doneHref,
            [
                new Notice("warn", new T("centre.secret_once")),
                new Facts(("centre.col.name", new Text(name)), ("centre.fact.client_id", new CopyText(clientId)), ("centre.fact.secret_value", new CopyText(secret))),
            ],
            [], [new LinkButton(doneHref, "centre.done", ButtonKind.Primary) { IconName = Ic.Check }]).Write(ref h);
}

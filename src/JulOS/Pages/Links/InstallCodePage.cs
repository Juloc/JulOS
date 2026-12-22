using Base.Core;
using Base.Service;
using Base.Ui;
using JulOS.Hub;

namespace JulOS.Links;

/// <summary>
/// An install code for a new app (step 4, decision 34): the owner says the address of the app, what it may be given and, for the sign-in, where it returns to and which roles it knows; the post makes the code (it asks "Really?" first, AUTH-15, decision 762: the form's own button is the press
/// and the post is run again after it) and answers with the page that shows it ONCE: the answer to the post, never to a visit and never after a redirect, so nothing keeps it. The app takes the code from its <c>install.json</c> at its first start. Every wrong field is named at once.
/// The owner of the centre alone.
/// </summary>
[Page("/centre/install", HubPermissions.Centre, MaxBody = 16 * 1024)]
public sealed class InstallCodePage(ReadCentre gate, IssueInstallCode issue) : Page
{
    private InstallCodeMade? _made;

    /// <summary>The rights the owner ticked, and the plain right <c>report</c> with them: with no tick at all the code carries nothing, so the form still says "no rights" (the empty check comes before <c>report</c> is added).</summary>
    private static string[] Ticked(FormData form)
    {
        string[] ticked = [.. LinkRules.Offered.Where(s => form.Get("scope_" + s) == "1")];
        return ticked.Length == 0 ? ticked : LinkRules.WithReport(ticked);
    }

    private static InstallCodeInput Read(FormData form) =>
        new(form.Get("origin"), form.Get("name"), form.Get("app_id"), Ticked(form), form.Get("signin_redirect"), form.Get("signin_post_logout"), form.Get("signin_roles"));

    public override async ValueTask Load(PageContext c)
    {
        var result = await c.Run(gate, default);          // the owner alone: a visit of anybody else is a 403 here, not only at the post
        if (!result.Ok) c.Fail(result.Error!);
    }

    public override async ValueTask<PageResult> Post(PageContext c, FormData form)
    {
        var result = await c.Run(issue, Read(form));
        if (!result.Ok) return PageResult.Again(result.Error!);
        _made = result.Value;
        return PageResult.Render();
    }

    public override void Define(PageBody page)
    {
        page.Title("link.install_title").Back("/centre");
        if (_made is { } made)
        {
            page.AddDialog(new DialogCard("link.install_made", "/centre",
                [
                    new Notice("warn", new T("link.code_once")),
                    new Facts(("link.col.origin", new Text(made.Origin)), ("link.code", new CopyText(made.Code)), ("link.code_until", new SayAt("link.code_until_at", "date", made.ExpiresAt))),
                    new Muted(new T("link.code_how")),
                ],
                [], [new LinkButton("/centre", "centre.done", ButtonKind.Primary) { IconName = Ic.Check }]));
            return;
        }
        const string id = "install-form";
        page.AddDialog(new DialogCard("link.install_title", "/centre",
            [
                new Muted(new T("link.install_intro")),
                new ProblemNotice(Form.Problem),
                new Form("/centre/install",
                    new FormControl("origin", "link.origin", Form, maxLength: 200, start: "").Hint("link.origin_hint").Hints("off").Raw().Required().Autofocus(),
                    new FormControl("name", "link.name", Form, maxLength: 60, start: "").Hints("off"),
                    new FormControl("app_id", "link.app_id", Form, maxLength: 64, start: "").Hint("link.app_id_hint").Hints("off").Raw(),
                    new FormCheck("scope_signin", "link.scope.signin", Form, start: true),
                    new FormCheck("scope_tools", "link.scope.tools", Form),
                    new FormCheck("scope_ai", "link.scope.ai", Form),
                    new FormCheck("scope_notify", "link.scope.notify", Form),
                    new FormCheck("scope_vault", "link.scope.vault", Form),
                    new FormCheck("scope_hosts", "link.scope.hosts", Form),
                    new FormCheck("scope_agent", "link.scope.agent", Form),
                    new FormCheck("scope_google", "link.scope.google", Form),
                    new FormCheck("scope_updates", "link.scope.updates", Form),
                    new FormControl("signin_redirect", "link.signin_redirect", Form, maxLength: 300, start: "").Hint("link.signin_redirect_hint").Hints("off").Raw(),
                    new FormControl("signin_post_logout", "link.signin_post_logout", Form, maxLength: 300, start: "").Hints("off").Raw(),
                    new FormControl("signin_roles", "link.signin_roles", Form, maxLength: 300, start: "admin, member").Hint("link.signin_roles_hint").Hints("off").Raw()) { Id = id },
            ],
            [], [new LinkButton("/centre", "common.cancel", ButtonKind.Quiet) { IconName = Ic.X }, new Button("link.make") { FormId = id, IconName = Ic.Plus }]));
    }
}

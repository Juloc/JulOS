using Base.Core;
using Base.Service;
using Base.Ui;
using Base.Web;
using Base.Web.Door;

namespace JulOS.Hub;

/// <summary>
/// "Signing in is not possible": where the doors of the sign-in centre lead a person whose request cannot be carried out, WITHOUT sending anything to an address that was not checked. The page says nothing of why: not whether the app exists, not which part of the
/// request was wrong (it would help whoever probes). The reason is one of three fixed words in the address; any other word shows the first one. Public: an app sends people here without a session.
/// </summary>
[Page(IssuerPaths.Problem, PageAttribute.Public)]
public sealed class IssuerProblemPage(BaseAppOptions options) : Page
{
    private string _code = "bad_request";

    public override ValueTask Load(PageContext c)
    {
        _code = c.Query("c") is "unavailable" or "too_many" ? c.Query("c")! : "bad_request";
        c.Respond(_code switch { "unavailable" => StatusCodes.Status503ServiceUnavailable, "too_many" => StatusCodes.Status429TooManyRequests, _ => StatusCodes.Status400BadRequest });
        return ValueTask.CompletedTask;
    }

    public override void Define(PageBody page)
    {
        page.Door().Title("oidc.problem.title");
        page.Add(new AuthCard(AppMark.Of(options), "oidc.problem.title", null, null, 0, 0, new Notice("warn", new T("oidc.problem." + _code)), new El(Tag.Div, new LinkButton("/", "oidc.to_julos", ButtonKind.Primary) { Wide = true }).Class("auth-form")));
    }
}

/// <summary>
/// "No access": the person is signed in but has no role in this app. No code is issued and nothing is sent to the app. The app is named by its public client id; an unknown one is named by no name at all.
/// </summary>
// Budget: the name of the app is read by an Execute service of the centre, which owns its connection (PERF-02).
[Budget(Calls = 3, Trips = 3)]
[Page(IssuerPaths.NoAccess, Permissions.Session)]
public sealed class IssuerNoAccessPage(ReadAppName readName, BaseAppOptions options) : Page
{
    private string? _app;

    public override async ValueTask Load(PageContext c)
    {
        var name = await c.Run(readName, c.Query("client_id"));
        if (name.Ok) _app = name.Value;
        c.Respond(StatusCodes.Status403Forbidden);
    }

    public override void Define(PageBody page)
    {
        page.Door().Title("oidc.noaccess.title");
        page.Add(new AuthCard(AppMark.Of(options), "oidc.noaccess.title", null, null, 0, 0, new Notice("warn", _app is null ? new T("oidc.noaccess.text_unknown") : new Say("oidc.noaccess.text", ("app", _app))), new El(Tag.Div, new LinkButton("/", "oidc.to_julos", ButtonKind.Primary) { Wide = true }).Class("auth-form")));
    }
}

/// <summary>"Signed out" after an app ended the session. The link back to the app appears only when the app has exactly one address entered for it (<see cref="ReadSignOut"/>): it is that address, never one from the request, and it is a link, not a redirect.</summary>
// Budget: see IssuerNoAccessPage.
[Budget(Calls = 3, Trips = 3)]
[Page(IssuerPaths.SignedOut, PageAttribute.Public)]
public sealed class IssuerSignedOutPage(ReadSignOut read, BaseAppOptions options) : Page
{
    private SignOutLook? _look;

    public override async ValueTask Load(PageContext c)
    {
        var look = await c.Run(read, new SignOutQuery(null, c.Query("client_id")));
        if (look.Ok) _look = look.Value;
    }

    public override void Define(PageBody page)
    {
        page.Door().Title("oidc.signedout.title");
        var items = new List<IComponent> { new El(Tag.P, new T("oidc.signedout.text")) };
        if (_look is { BackUri: { } uri, BackName: { } name }) items.Add(new El(Tag.P, new El(Tag.A, new Say("oidc.signedout.back", ("app", name))).Set(Attr.Href, uri)));
        items.Add(new El(Tag.Div, new LinkButton("/", "oidc.to_julos", ButtonKind.Primary) { Wide = true }).Class("auth-form"));
        page.Add(new AuthCard(AppMark.Of(options), "oidc.signedout.title", null, null, 0, 0, [.. items]));
    }
}

/// <summary>
/// "Sign out of JulOS?": the question an app's request to end the session leads to when its hint does not fit the session that would be ended (a request from an outside page must not sign anybody out silently). One form, posted to this very address (so the request is
/// read again from the address); it carries the session's form token as every form does (SEC-04). The sign-out is the same as the base's, and the apps hear of it through their logout tokens. Then back to the app only for a valid hint and an exactly registered address.
/// </summary>
// Budget: the hint is read by an Execute service of the centre, which owns its connections (PERF-02).
[Budget(Calls = 3, Trips = 3)]
[Page(IssuerPaths.EndSessionConfirm, Permissions.Session, MaxBody = 4096)]
public sealed class IssuerEndSessionPage(ReadSignOut read, SignOutThroughApp signOut, BaseAppOptions options) : Page
{
    private string _here = IssuerPaths.EndSessionConfirm;

    public override ValueTask Load(PageContext c)
    {
        _here = c.Here;
        return ValueTask.CompletedTask;
    }

    public override async ValueTask<PageResult> Post(PageContext c, FormData form)
    {
        var look = await c.Run(read, new SignOutQuery(c.Query("id_token_hint"), c.Query("client_id")));
        var hint = look.Ok ? look.Value.Hint : null;
        var wanted = c.Query("post_logout_redirect_uri");
        var target = hint is not null && wanted is not null && hint.App.PostLogoutUris.Contains(wanted, StringComparer.Ordinal) ? wanted : null;
        var ended = await c.Run(signOut, hint?.App.Name);
        if (!ended.Ok) return PageResult.Fail(ended.Error!);
        if (target is not null && Base.Ui.GoOn.Allowed(target))
            return PageResult.SignedOutAway(IssuerRules.WithQuery(target, ("state", c.Query("state") is { } s && IssuerRules.OpaqueOk(s) ? s : null)));
        return PageResult.SignedOut(IssuerPaths.SignedOut + (c.Query("client_id") is { } id ? "?client_id=" + Uri.EscapeDataString(id) : ""));
    }

    public override void Define(PageBody page)
    {
        page.Door().Title("oidc.end.title");
        page.Add(new AuthCard(AppMark.Of(options), "oidc.end.title", null, null, 0, 0,
            new El(Tag.P, new T("oidc.end.text")),
            new Form(_here, new El(Tag.Div, new Button("oidc.end.go", ButtonKind.Primary) { IconName = Ic.Check }, new LinkButton("/", "oidc.cancel", ButtonKind.Quiet) { IconName = Ic.X }).Class("form-actions").Class("reverse"))));
    }
}

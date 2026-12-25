using Base.Service;
using Base.Ui;
using Base.Web.Notifications;
using JulOS.Hub;

namespace JulOS.Access;

/// <summary>The question about one request for access (decision 28): the role the person gets (the form suggests the default role of the app) and a way to turn the request away. The owner alone; a request that was answered meanwhile is a 404.</summary>
[Budget(Calls = 3, Trips = 12)]
[Page("/centre/apps/{id:guid}/requests/{userId:guid}", HubPermissions.Centre, MaxBody = 4096)]
public sealed class RequestApprovePage(ReadApp read, ApproveAppRequest approve, Notifier notifier) : Page
{
    private AppView _app = default!;
    private AppRequest _request = default!;

    private static Guid IdOf(PageContext c) => c.RouteGuid("id") ?? Guid.Empty;

    private static Guid UserOf(PageContext c) => c.RouteGuid("userId") ?? Guid.Empty;

    public override async ValueTask Load(PageContext c)
    {
        var result = await c.Run(read, IdOf(c));
        if (!result.Ok) { c.Fail(result.Error!); return; }
        if (result.Value.Requests.FirstOrDefault(r => r.UserId == UserOf(c)) is not { } request) { c.Fail(AccessErrors.RequestMissing); return; }
        _app = result.Value.Shown;
        _request = request;
    }

    public override async ValueTask<PageResult> Post(PageContext c, FormData form)
    {
        var id = IdOf(c);
        var result = await c.Run(approve, new RequestDecision(id, UserOf(c), form.Get("role")));
        if (result.Ok)
        {
            await RequestNoticeWorker.ResolveAsync(notifier, c.Caller!.UserId, id, UserOf(c), c.Ct);
            return PageResult.Redirect($"/centre/apps/{id}", "access.approved");
        }
        return result.Error!.Code == AccessErrors.RequestMissing.Code ? PageResult.Redirect($"/centre/apps/{id}") : PageResult.Again(result.Error);
    }

    public override void Define(PageBody page)
    {
        const string id = "request-approve-form";
        var choices = _app.Roles.Select(r => new Choice(r, "", Text: r)).ToArray();
        var start = RegistrationModes.DefaultRole(_app.Roles, _app.DefaultRole) ?? _app.Roles.FirstOrDefault() ?? "";
        page.Title("access.request_title").AddDialog(new DialogCard("access.request_title", $"/centre/apps/{_app.Id}",
            [
                new ProblemNotice(Form.Problem),
                new Muted(new Say("access.request_text", ("name", _request.Name), ("app", _app.Name))),
                new Form($"/centre/apps/{_app.Id}/requests/{_request.UserId}", new FormSelect("role", "centre.col.role", Form, choices, start)) { Id = id },
            ],
            [new LinkButton($"/centre/apps/{_app.Id}/requests/{_request.UserId}/refuse", "access.refuse", ButtonKind.QuietDanger) { IconName = Ic.X }],
            [new LinkButton($"/centre/apps/{_app.Id}", "common.cancel", ButtonKind.Quiet) { IconName = Ic.X }, new Button("access.approve") { FormId = id, IconName = Ic.Check }], size: 's'));
    }
}

/// <summary>The question before a request is turned away (DIALOG-01). The person keeps their account and may ask again.</summary>
[Budget(Calls = 3, Trips = 12)]
[Page("/centre/apps/{id:guid}/requests/{userId:guid}/refuse", HubPermissions.Centre, MaxBody = 4096)]
public sealed class RequestRefusePage(ReadApp read, RefuseAppRequest refuse, Notifier notifier) : Page
{
    private AppView _app = default!;
    private AppRequest _request = default!;

    private static Guid IdOf(PageContext c) => c.RouteGuid("id") ?? Guid.Empty;

    private static Guid UserOf(PageContext c) => c.RouteGuid("userId") ?? Guid.Empty;

    public override async ValueTask Load(PageContext c)
    {
        var result = await c.Run(read, IdOf(c));
        if (!result.Ok) { c.Fail(result.Error!); return; }
        if (result.Value.Requests.FirstOrDefault(r => r.UserId == UserOf(c)) is not { } request) { c.Fail(AccessErrors.RequestMissing); return; }
        _app = result.Value.Shown;
        _request = request;
    }

    public override async ValueTask<PageResult> Post(PageContext c, FormData form)
    {
        var id = IdOf(c);
        var result = await c.Run(refuse, new RequestDecision(id, UserOf(c), null));
        if (result.Ok)
        {
            await RequestNoticeWorker.ResolveAsync(notifier, c.Caller!.UserId, id, UserOf(c), c.Ct);
            return PageResult.Redirect($"/centre/apps/{id}", "access.refused");
        }
        return result.Error!.Code == AccessErrors.RequestMissing.Code ? PageResult.Redirect($"/centre/apps/{id}") : PageResult.Again(result.Error);
    }

    public override void Define(PageBody page) =>
        page.Title("access.refuse_title").AddDialog(new ConfirmDialog("access.refuse_title",
            [new Muted(new Say("access.refuse_text", ("name", _request.Name), ("app", _app.Name)))],
            "access.refuse", $"/centre/apps/{_app.Id}/requests/{_request.UserId}/refuse", $"/centre/apps/{_app.Id}/requests/{_request.UserId}", problem: Form.Problem));
}

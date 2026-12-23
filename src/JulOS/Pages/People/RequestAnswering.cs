using Base.Accounts;
using Base.Core;
using Base.Service;
using Base.Ui;
using Base.Web.Notifications;
using JulOS.Access;

namespace JulOS.People;

/// <summary>
/// The answer to a request to join an app, the same wherever it is pressed (the list of the people, or the buttons of the owner's notification): the app's default role or a no, the person is told of a yes in their own language, and the owner's notification of the request loses its
/// buttons. The services check the owner.
/// </summary>
public sealed class RequestAnswering(ApproveAppRequest approve, RefuseAppRequest refuse, Notifier notifier, TextCatalog texts)
{
    /// <summary>Null: done. A request somebody else has answered meanwhile gives <c>access.request_missing</c>.</summary>
    public async ValueTask<Error?> AnswerAsync(PageContext c, WaitingRequest request, string? role, bool allow)
    {
        var done = allow ? await c.Run(approve, new RequestDecision(request.AppId, request.UserId, role)) : await c.Run(refuse, new RequestDecision(request.AppId, request.UserId, null));
        if (!done.Ok) return done.Error;
        await RequestNoticeWorker.ResolveAsync(notifier, c.Caller!.UserId, request.AppId, request.UserId, c.Ct);
        if (allow) await TellAsync(request, c.Ct);
        return null;
    }

    private Task TellAsync(WaitingRequest r, CancellationToken ct)
    {
        var body = PersonParts.Words(texts, r.Lang, "persons.notice_body").Replace("{app}", new string([.. r.AppName.Where(x => !char.IsControl(x))]));
        return notifier.SendAsync(r.UserId, new NotificationDraft(RequestNoticeWorker.Kind, PersonParts.Words(texts, r.Lang, "persons.notice_title"),
            body.Length > NotificationRules.MaxBody ? body[..NotificationRules.MaxBody] : body, "/", "info", "allowed" + r.AppId.ToString("N")), ct);
    }
}

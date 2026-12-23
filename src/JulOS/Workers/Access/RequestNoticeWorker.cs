using Base.Accounts;
using Base.Core;
using Base.Service;
using Base.Ui;
using Base.Web.Notifications;

namespace JulOS.Access;

/// <summary>
/// Tells the owner of the centre that a person asks to join an app (night 13 Dec: "My apps" is gone, so the waiting requests need their own way to the owner). Every few seconds it takes the requests that were not announced yet (<c>app_requests.notified</c>), sends ONE notice
/// of the base's <see cref="Notifier"/> to the owner (the bell, the toast, the push) that links to the people app (/persons, the requests on top: the base's notifications carry no buttons), and marks the row. It works from the committed rows, so a registration that rolled back is never announced. The kind is <c>access</c>, the key
/// the pair of person and app, so a later notice of the same request replaces the first. A failure is logged and tried again in the next round; the request is on the app's page all the same. It has no SQL of its own: a service reads, a service marks (SVC-01).
/// </summary>
public sealed class RequestNoticeWorker(IServiceScopeFactory scopes, ReadRequestNotices read, MarkRequestAnnounced mark, Notifier notifier, TextCatalog texts, ILogger<RequestNoticeWorker> log) : BackgroundService
{
    public const string Kind = "access";
    public static readonly TimeSpan Every = TimeSpan.FromSeconds(15);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(Every);
        try
        {
            do
            {
                try { await RoundAsync(stoppingToken); }
                catch (Exception e) when (e is not OperationCanceledException) { log.LogWarning("The requests to join an app could not be announced ({Type})", e.GetType().Name); }
            }
            while (await timer.WaitForNextTickAsync(stoppingToken).ConfigureAwait(false));
        }
        catch (OperationCanceledException) { }          // the stop of the host, also when it is disposed without a stop
    }

    /// <summary>One round: the requests and the owner come from a service, the notice goes out through the base's <see cref="Notifier"/>, and a service marks each request after its notice. The services run the way a request runs them (<see cref="RequestScope"/>), so the framework's rules hold.</summary>
    public async Task RoundAsync(CancellationToken ct)
    {
        await using var scope = scopes.CreateAsyncScope();
        var run = scope.ServiceProvider.GetRequiredService<RequestScope>();
        var round = await run.Run(read, default(None), ct);
        if (!round.Ok) throw new InvalidOperationException(round.Error!.Code);
        var notices = round.Value;
        var set = notices.Owner is null ? null : texts.For(notices.OwnerLang);
        foreach (var row in notices.Requests)
        {
            if (notices.Owner is { } to) await notifier.SendAsync(to, Draft(set!, row.AppId, row.UserId, row.AppName, row.Person), ct);
            var marked = await run.Run(mark, new AppRequestKey(row.AppId, row.UserId), ct);          // no owner: nobody to tell, the request still waits on the app's page
            if (!marked.Ok) throw new InvalidOperationException(marked.Error!.Code);
        }
    }

    /// <summary>The notification for a request, in the language of <paramref name="set"/>: plain text, cut to the limits, linking to the people app, where the request stands on top with Allow and Refuse.</summary>
    public static NotificationDraft Draft(TextSet set, Guid app, Guid user, string appName, string person)
    {
        static string Plain(string s) => new([.. s.Where(c => !char.IsControl(c))]);
        static string Text(TextSet set, string key) => System.Text.Encoding.UTF8.GetString(set.Get(key));
        var body = Text(set, "notice.access.body").Replace("{person}", Plain(person)).Replace("{app}", Plain(appName));
        return new NotificationDraft(Kind, Text(set, "notice.access.title"), body.Length > NotificationRules.MaxBody ? body[..NotificationRules.MaxBody] : body,
            "/persons", "info", app.ToString("N") + user.ToString("N"));
    }
}

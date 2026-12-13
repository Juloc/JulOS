using Base.Ui;
using Base.Accounts;
using Base.Data;
using Base.Web.Notifications;
using JulOS.Hub;
using Npgsql;

namespace JulOS.Access;

/// <summary>
/// Tells the owner of the centre that a person asks to join an app (night 13 Dec: "My apps" is gone, so the waiting requests need their own way to the owner). Every few seconds it takes the requests that were not announced yet (<c>app_requests.notified</c>), sends ONE notice
/// of the base's <see cref="Notifier"/> to the owner (the bell, the toast, the push) that links to the existing page of the request, and marks the row. It works from the committed rows, so a registration that rolled back is never announced. The kind is <c>access</c>, the key
/// the pair of person and app, so a later notice of the same request replaces the first. A failure is logged and tried again in the next round; the request is on the app's page all the same.
/// </summary>
public sealed class RequestNoticeWorker(Notifier notifier, TextCatalog texts, NpgsqlDataSource db, ILogger<RequestNoticeWorker> log) : BackgroundService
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

    public async Task RoundAsync(CancellationToken ct)
    {
        var rows = await db.QueryAsync("select q.app_id, q.user_id, a.name, u.name from app_requests q join oidc_apps a on a.id = q.app_id join users u on u.id = q.user_id where not q.notified order by q.created_at limit 20",
            r => (App: r.GetGuid(0), User: r.GetGuid(1), AppName: r.GetString(2), Name: r.GetString(3)), ct);
        if (rows.Count == 0) return;
        var owner = await db.ScalarAsync<Guid?>(IssuerOwner.IdSql, ct);
        foreach (var row in rows)
        {
            if (owner is { } to)
            {
                var lang = await db.ScalarAsync<string?>("select value #>> '{}' from user_settings where user_id = $1 and key = 'lang'", ct, to);
                await notifier.SendAsync(to, Draft(texts.For(lang), row.App, row.User, row.AppName, row.Name), ct);
            }
            await db.ExecAsync("update app_requests set notified = true where app_id = $1 and user_id = $2", ct, row.App, row.User);          // no owner: nobody to tell, the request still waits on the app's page
        }
    }

    /// <summary>The notification for a request, in the language of <paramref name="set"/>: plain text, cut to the limits, linking to the page of the request (a path of this server).</summary>
    public static NotificationDraft Draft(TextSet set, Guid app, Guid user, string appName, string person)
    {
        static string Plain(string s) => new([.. s.Where(c => !char.IsControl(c))]);
        static string Text(TextSet set, string key) => System.Text.Encoding.UTF8.GetString(set.Get(key));
        var body = Text(set, "notice.access.body").Replace("{person}", Plain(person)).Replace("{app}", Plain(appName));
        return new NotificationDraft(Kind, Text(set, "notice.access.title"), body.Length > NotificationRules.MaxBody ? body[..NotificationRules.MaxBody] : body,
            $"/centre/apps/{app:D}/requests/{user:D}", "info", app.ToString("N") + user.ToString("N"));
    }
}

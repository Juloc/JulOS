using Base.Accounts;
using Base.Web;
using Base.Web.Notifications;
using JulOS.Hosts;

namespace JulOS.Notify;

/// <summary>
/// Delivers a message of an app to the people <see cref="ResolveNotice"/> found (decision 65): the limits (20 an hour for the app, 5 an hour for a person of an app), the dropping of a key that was delivered already, then the base's <see cref="Notifier"/> for each person (the bell and the phone's
/// push, SHELL-05; it stores the notification in the person's own rows; <c>level</c> is the bell's, info for an app of the family and the message's severity for a foreign app). The title always begins with the app's name. A line in the history for each person says app, audience as eight characters and the result, never a title, a body or a link. A failing person does not stop the others.
/// </summary>
public sealed class NoticeDelivery(Notifier notifier, Hits hits, NotifyDedupe dedupe, AuditStore audit, ILogger<NoticeDelivery> log)
{
    public const string Kind = "app.notice";

    public async Task<NoticeOutcome> DeliverAsync(NotifyAsk ask, NoticePlan plan, CancellationToken ct, string level = "info")
    {
        var m = ask.Message;
        // the dedupe key holds the whole audience, the person in its one written form (any spelling of a sub is the same person); only the history line gets the short form
        var audience = m.Audience.Person is { } p ? "person=" + (Guid.TryParse(p, out var sub) ? sub.ToString("D") : p) : "role=" + m.Audience.Role;
        var shown = m.Audience.Person is not null ? audience[..Math.Min("person=".Length + 8, audience.Length)] : audience;
        var who = "app:" + ask.AppName;
        // the same key was delivered already: dropped, and it does not count against the limit
        if (m.Dedupe is { } d && dedupe.Seen(ask.AppId, audience, d))
        {
            await Line(who, "dropped:duplicate", shown, ct);
            return new NoticeOutcome("duplicate", false, []);
        }
        if (!hits.Allow("notify-app:" + ask.AppId.ToString("N"), NotifyRules.PerAppPerHour, NotifyRules.Hour))
        {
            await Line(who, "dropped:app_limit", shown, ct);
            return new NoticeOutcome(null, true, []);
        }
        if (plan.Recipients.Count == 0)
        {
            await Line(who, "dropped:no_recipient", shown, ct);
            return new NoticeOutcome("no_recipient", false, []);
        }
        var link = NotifyRules.Join(ask.Origin, m.Href);
        if (link is not null && !NotificationRules.LinkOk(link)) link = null;          // only a path of this server or https may be a link: an app at http gets none
        // the app's id at the sign-in centre, the one the desk's icon door knows: the phone shows that app's icon (base decision 1089)
        var draft = new NotificationDraft(Kind, NotifyRules.Title(ask.AppName, m.Title), m.Body.Trim(), link, level) { IconApp = plan.OidcAppId?.ToString("D"), FromName = NotifyRules.Name(ask.AppName) is { Length: > 0 } name ? name : null };
        var results = new List<NoticeResult>();
        foreach (var person in plan.Recipients)
        {
            string delivered;
            if (!hits.Allow($"notify-person:{ask.AppId:N}:{person.UserId:N}", NotifyRules.PerPersonPerHour, NotifyRules.Hour)) delivered = "limit";
            else
            {
                try { await notifier.SendAsync(person.UserId, draft, ct); delivered = "hub"; }
                catch (Exception e) when (e is not OperationCanceledException) { log.LogWarning("A message of an app could not be delivered ({Type})", e.GetType().Name); delivered = "failed"; }
            }
            results.Add(new NoticeResult(person.Sub, delivered));
            await Line(who, delivered == "hub" ? "sent" : "dropped:" + delivered, shown, ct);
        }
        // the key counts as delivered when at least one person got the message; at the limit or on a failure it stays free
        if (m.Dedupe is { } key && results.Any(r => r.Delivered == "hub")) dedupe.Record(ask.AppId, audience, key);
        return new NoticeOutcome(null, false, results);
    }

    private async Task Line(string who, string result, string audience, CancellationToken ct)
    {
        try { await audit.AddAsync(who, "app.notify", null, result + " " + audience, ct); }
        catch (Exception e) when (e is Npgsql.NpgsqlException or InvalidOperationException) { log.LogError("A message of an app: the history line could not be written ({Type})", e.GetType().Name); }
    }
}

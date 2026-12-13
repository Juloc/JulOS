using Base.Ui;
using Base.Web.Notifications;
using Base.Accounts;
using JulOS.Tools;
using Npgsql;
using Base.Data;

namespace JulOS.Notify;

/// <summary>
/// Tells the person that an AI asks for their approval (docs/ON-BASE.md step 5b, decision 66): one notification of the base's <see cref="Notifier"/> (the bell, the toast and the phone's push) for a request that was just made, after the write that made it has committed
/// (the door calls it once the service has returned). The kind is <c>approval</c>, the key is the id of the request, so the notice of one request is one row that a later call replaces, and the link is <c>/approvals/&lt;id&gt;</c>, a path of this server. The text is in the language the
/// person chose (German when they chose none), made of the client, the tool and the app as the request names them: plain text, cut to the limits. A failure is logged and never reaches the AI app: the request is on <c>/approvals</c> all the same.
/// </summary>
public sealed class ApprovalNotices(Notifier notifier, TextCatalog texts, NpgsqlDataSource db, ILogger<ApprovalNotices> log)
{
    public const string Kind = "approval";

    public async Task SendAsync(ProposalMade made, CancellationToken ct)
    {
        if (made.Notice is not { } n) return;
        try
        {
            var lang = await db.ScalarAsync<string?>("select value #>> '{}' from user_settings where user_id = $1 and key = 'lang'", ct, n.Person);
            await notifier.SendAsync(n.Person, Draft(texts.For(lang), made.Proposal, n), ct);
        }
        catch (Exception e) when (e is not OperationCanceledException) { log.LogWarning("The notice of an approval could not be sent ({Type})", e.GetType().Name); }
    }

    /// <summary>The notification for a request, in the language of <paramref name="set"/> (pure apart from the text).</summary>
    public static NotificationDraft Draft(TextSet set, Guid id, ProposalNotice n)
    {
        static string Plain(string s) => new([.. s.Where(c => !char.IsControl(c))]);
        var body = Text(set, "notice.approval.body").Replace("{client}", Plain(n.Client)).Replace("{tool}", Plain(n.Tool)).Replace("{app}", Plain(n.App));
        return new NotificationDraft(Kind, Text(set, "notice.approval.title"), body.Length > NotificationRules.MaxBody ? body[..NotificationRules.MaxBody] : body, "/approvals/" + id.ToString("D"), "info", id.ToString("D"));
    }

    private static string Text(TextSet set, string key) => System.Text.Encoding.UTF8.GetString(set.Get(key));
}

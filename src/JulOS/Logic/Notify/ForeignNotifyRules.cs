using Base.Web;
using Base.Accounts;

namespace JulOS.Notify;

/// <summary>A message of a foreign app after its checks, as <see cref="NoticeDelivery"/> takes it: cut to what the bell holds, the level in the bell's words, the link a path of the app's own origin.</summary>
public sealed record ForeignMessage(HubMessage Message, string Level, string Audience, Guid? To);

/// <summary>
/// The rules of the messages a foreign app tells (decision 129): <c>title</c> 1 to 200, <c>text</c> 0 to 2000 characters, <c>severity</c> info, success, warning or error, an optional <c>link</c> that is a path of the app or an address on the app's OWN origin (anything else is refused), an optional
/// <c>key</c> (the dedupe key) and the audience <c>admins</c>, <c>everyone</c> or <c>person</c> with <c>to</c>. The limits are wide on purpose and the bell's are narrower (<see cref="NotificationRules"/>): what does not fit is cut with an ellipsis, never refused. Pure.
/// </summary>
public static class ForeignNotifyRules
{
    public const int MaxTitle = 200, MaxText = 2000, MaxKey = HubMessage.MaxDedupe;
    public const string Admins = "admins", Everyone = "everyone", Person = "person", Kind = "foreign";

    /// <summary>The level of the bell for a severity word, or null for a word that is none.</summary>
    public static string? LevelOf(string? severity) => severity switch { null or "info" => "info", "success" => "ok", "warning" => "warn", "error" => "danger", _ => null };

    private static string Cut(string text, int max) => text.Length <= max ? text : text[..(max - 1)] + "…";

    /// <summary>The body as it is checked: a refusal for anything wrong, with the code the app reads and a text; else the message ready for delivery.</summary>
    public static (ForeignMessage? Message, (string Code, string Text)? Problem) Check(string appName, string clientOrigin, string? title, string? text, string? severity, string? link, string? key, string? audience, string? to)
    {
        if (string.IsNullOrWhiteSpace(title) || title.Trim().Length > MaxTitle || title.Any(char.IsControl)) return (null, ("bad_title", "title: 1 to " + MaxTitle + " characters of text, one line."));
        text ??= "";
        if (text.Trim().Length > MaxText || text.Any(c => char.IsControl(c) && c is not '\n')) return (null, ("bad_text", "text: at most " + MaxText + " characters of text."));
        if (LevelOf(severity) is not { } level) return (null, ("bad_severity", "severity: info, success, warning or error."));
        if (key is { } k && (k.Length is 0 or > MaxKey || k.Any(char.IsControl))) return (null, ("bad_key", "key: 1 to " + MaxKey + " characters."));
        if (audience is not (Admins or Everyone or Person)) return (null, ("bad_audience", "audience: admins, everyone or person."));
        Guid? who = null;
        if (audience == Person)
        {
            if (!Guid.TryParse(to, out var sub)) return (null, ("bad_audience", "to: the sub of the person at JulOS."));
            who = sub;
        }
        string? href = null;
        if (link is not null)
        {
            href = HrefOf(link, clientOrigin);
            if (href is null) return (null, ("bad_link", "link: a path of the app, or an address on the app's own origin."));
        }
        // the bell's title is "<app name>: <title>" and holds 120 characters; the body 300
        var name = new string([.. appName.Where(c => !char.IsControl(c))]).Trim();
        var room = NotificationRules.MaxTitle - Math.Min(name.Length, NotifyRules.MaxName) - 2;
        var message = new HubMessage(Kind, Cut(title.Trim(), room), Cut(text.Trim(), NotificationRules.MaxBody), audience == Person ? HubAudience.OfPerson(who!.Value.ToString("D")) : HubAudience.OfRole(audience), href, key);
        return (new ForeignMessage(message, level, audience, who), null);
    }

    /// <summary>The path a link stands for: a path of the app as it is, or an https address whose origin is the client's own (no user, no other host, no other port), cut to its path and query. Null for anything else, also a path that is too long or odd.</summary>
    public static string? HrefOf(string link, string clientOrigin)
    {
        var href = link;
        if (!link.StartsWith('/'))
        {
            if (!Uri.TryCreate(link, UriKind.Absolute, out var uri) || uri.Scheme != Uri.UriSchemeHttps || uri.UserInfo.Length > 0 || !Uri.TryCreate(clientOrigin, UriKind.Absolute, out var own)) return null;
            if (!string.Equals(uri.Host, own.Host, StringComparison.OrdinalIgnoreCase) || uri.Port != own.Port) return null;
            href = uri.PathAndQuery;
        }
        return HubMessage.HrefProblem(href) is null ? href : null;
    }
}

using Base.Accounts;
using Base.Ui;
using Base.Web.Notifications;

namespace JulOS.Updates;

/// <summary>
/// The notices of the updates (decision 14.12 of the plan, docs/UPDATES-DOOR.md): <c>update.available</c> once per item and version, <c>update.done</c> and <c>update.put_back</c> once per job. Pure: the text in the language of the person (the texts <c>notice.update.*</c>),
/// plain, cut to the limits of the base's notifications. The key of a notice is what makes it one: a later one of the same kind and key replaces the first.
/// </summary>
public static class UpdateNotices
{
    public const string Available = "update.available", DoneKind = "update.done", PutBackKind = "update.put_back";

    public static string KindOf(string notice) => notice switch { "done" => DoneKind, "put_back" => PutBackKind, _ => Available };

    public static NotificationDraft Draft(TextSet set, UpdateNotice n)
    {
        static string Plain(string? s) => new([.. (s ?? "").Where(c => !char.IsControl(c))]);
        var tail = n.Kind switch { "done" => "done", "put_back" => "put_back", _ => "available" };
        string Text(string part) => System.Text.Encoding.UTF8.GetString(set.Get($"notice.update.{tail}.{part}"));
        var body = Text("body").Replace("{name}", Plain(n.Name)).Replace("{from}", Plain(n.From ?? "?")).Replace("{to}", Plain(n.To));
        var key = n.Kind == "available" ? n.ItemId + "@" + n.To : n.JobId?.ToString("N") ?? n.ItemId;
        return new NotificationDraft(KindOf(n.Kind), Text("title"), body.Length > NotificationRules.MaxBody ? body[..NotificationRules.MaxBody] : body, "/", n.Kind == "put_back" ? "warn" : n.Kind == "done" ? "ok" : "info",
            key.Length > NotificationRules.MaxKey ? key[..NotificationRules.MaxKey] : key);
    }
}

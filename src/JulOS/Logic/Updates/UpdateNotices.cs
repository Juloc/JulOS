using Base.Accounts;
using Base.Ui;
using Base.Web.Notifications;

namespace JulOS.Updates;

/// <summary>
/// The notices of the updates (decision 14.12 of the plan, docs/UPDATES-DOOR.md): <c>update.available</c> once per item and version, <c>update.done</c> and <c>update.put_back</c> once per job. Pure: the text in the language of the person (the texts <c>notice.update.*</c>),
/// plain, cut to the limits of the base's notifications. The key names the app or machine (<c>item@version</c> for available, the item for the others); of all notices of one item only the newest stays (<see cref="Stale"/>).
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
        var key = n.Kind == "available" ? n.ItemId + "@" + n.To : n.ItemId;
        return new NotificationDraft(KindOf(n.Kind), Text("title"), body.Length > NotificationRules.MaxBody ? body[..NotificationRules.MaxBody] : body, "/", n.Kind == "put_back" ? "warn" : n.Kind == "done" ? "ok" : "info",
            key.Length > NotificationRules.MaxKey ? key[..NotificationRules.MaxKey] : key);
    }

    /// <summary>
    /// The notices to take away: for each person and item all but the newest; the newest "available" when its version is not the offered one; the newest "put back" when the update is offered no more. "done" says what happened and stays until a newer one of the item comes.
    /// <paramref name="offered"/> is item to version of what still waits, <paramref name="jobs"/> the item of each job (earlier notices carry the job's id; a job forgotten after a month takes its notice with it). Pure.
    /// </summary>
    public static IReadOnlyList<NoticeRow> Stale(IReadOnlyList<NoticeRow> rows, IReadOnlyDictionary<string, string> offered, IReadOnlyDictionary<string, string> jobs)
    {
        (string? Item, string? Version) Read(NoticeRow r)
        {
            var key = r.Key ?? "";
            if (r.Kind == Available) return key.LastIndexOf('@') is var at and > 0 ? (key[..at], key[(at + 1)..]) : (null, null);
            if (jobs.TryGetValue(key, out var item)) return (item, null);
            return Guid.TryParseExact(key, "N", out _) ? (null, null) : (key, null);
        }
        var stale = new List<NoticeRow>();
        foreach (var group in rows.Where(r => r.Kind is Available or DoneKind or PutBackKind).Select(r => (Row: r, Read: Read(r))).GroupBy(x => (x.Row.Person, Item: x.Read.Item ?? "?" + x.Row.Id)))
        {
            var (newest, read) = group.MaxBy(x => x.Row.Id);
            stale.AddRange(group.Where(x => x.Row.Id != newest.Id).Select(x => x.Row));
            var gone = read.Item is null
                || newest.Kind == Available && !(offered.TryGetValue(read.Item, out var to) && to == read.Version)
                || newest.Kind == PutBackKind && !offered.ContainsKey(read.Item);
            if (gone) stale.Add(newest);
        }
        return stale;
    }
}

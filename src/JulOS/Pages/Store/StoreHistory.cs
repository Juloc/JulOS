using System.Globalization;
using Base.Ui;
using JulOS.Links;

namespace JulOS.Store;

/// <summary>
/// The history of the store's jobs as the base's timeline: days as heads, per entry the app's picture, one sentence made of what the job says ("Todo updated to 1.3.1", "Installing Notes failed"), the time and the state. Used by the administration and by an app's page.
/// </summary>
internal sealed class StoreHistory(IReadOnlyList<InstallRow> rows, Func<string, string?> picture) : IComponent
{
    /// <summary>The entries take the whole width of their column (the administration).</summary>
    public bool Wide { get; init; }

    public void Write(ref Html h)
    {
        var entries = new List<TimelineEntry>(rows.Count);
        Span<char> date = stackalloc char[Format.BufferSize];
        foreach (var row in rows)
        {
            var sentence = Words(ref h, Sentence(row), row);
            // an older day as "Tue, 22 Dec"; today and yesterday keep their words (the timeline's own)
            var day = Format.DayDiff(row.StartedAt, h.Context.Now, h.Context.Zone) < -1 ? new string(date[..Format.ShortDate(date, row.StartedAt, h.Context.Now, h.Context.Zone, h.Texts.Format)]) : null;
            // a done entry says all in its sentence; a running one says so, a failed one says why
            string? meta = null;
            if (row.State == "running") meta = Words(ref h, "store.job.running", row);
            else if (row.State == "failed" && row.Why is { } why) meta = why;          // the docker app's reason, in place of JulOS's own sentence
            else if (row.State == "failed")
            {
                var (key, values) = StoreTimeline.Outcome(row);
                meta = values.Aggregate(Words(ref h, key, row), (text, v) => text.Replace("{" + v.Item1 + "}", v.Item2, StringComparison.Ordinal));
            }
            entries.Add(new TimelineEntry(day, row.State == "done" ? "ok" : row.State == "failed" ? "danger" : "warn", sentence, Meta: meta, IconName: row.State == "running" ? Ic.Clock : null)
            {
                At = row.StartedAt, ImageHref = picture(row.App), Href = "/store/installs/" + row.Id.ToString("D", CultureInfo.InvariantCulture),
            });
        }
        new Timeline("store.recent", entries) { Wide = Wide }.Write(ref h);
    }

    private static string Words(ref Html h, string key, InstallRow row) =>
        System.Net.WebUtility.HtmlDecode(h.Plain(key)).Replace("{app}", row.Label, StringComparison.Ordinal).Replace("{version}", row.Version ?? "", StringComparison.Ordinal);

    /// <summary>The text key of an entry: a reinstall that brought a newer version is an update, one that did not is a repair, one with no version known is a renewal.</summary>
    internal static string Sentence(InstallRow row)
    {
        var what = row.Kind != "reinstall" ? row.Kind : row.Version is null || row.WasVersion is null ? "renew" : BaseVersions.Compare(row.Version, row.WasVersion) > 0 ? "update" : "repair";          // an old row knows no version: neither word is guessed
        if (row.State == "failed") return row.Outcome == "rolled_back" ? "store.hist.rolled_back" : "store.hist." + what + ".failed";
        return "store.hist." + what + (row.State == "running" ? ".running" : ".done");
    }
}

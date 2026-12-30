using System.Text.Json;
using Base.Ui;
using Base.Web.Desk;

namespace JulOS.Desktop;

/// <summary>
/// The widgets the linked apps tell in their <c>/api/about</c>, kept in memory (decision 68): by origin, with the time they were read. <see cref="RefreshAsync"/> reads the apps whose origin a window may frame (<see cref="DeskMemory.Origins"/>: an app that is not framed shows its widget as a link at
/// most, so there is nothing to ask), one after the other, a failure keeps the old answer, and an answer older than <see cref="Stale"/> is not used. <see cref="Entries"/> makes the entries the desk passes: only for the apps the person has a tile for, only when the app's origin is on the list of
/// frames, and every field checked by <see cref="WidgetCatalog.FromAbout"/> (the origin, a plain id, the path exactly <c>/widgets/&lt;name&gt;</c>, only the three sizes, at most 12, names without control characters).
/// </summary>
public sealed class AboutMemory(TimeProvider time)
{
    public static readonly TimeSpan Stale = TimeSpan.FromHours(1);

    private readonly Lock _gate = new();
    private Dictionary<string, (JsonElement Widgets, DateTimeOffset At)> _byOrigin = [];
    private Dictionary<string, (bool Answered, DateTimeOffset At)> _reach = [];
    private HashSet<string> _old = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Whether the app at <paramref name="origin"/> was, at its last answer, too old for a desk with several accounts. Kept without an age: an app that stopped answering stays as it was known.</summary>
    public bool TooOld(string origin)
    {
        lock (_gate) return _old.Contains(origin);
    }

    /// <summary>Notes whether the app at <paramref name="origin"/> answered its last read (the diagnose page counts an app that does not).</summary>
    public void Reached(string origin, bool answered)
    {
        lock (_gate) _reach = new Dictionary<string, (bool, DateTimeOffset)>(_reach, StringComparer.OrdinalIgnoreCase) { [origin] = (answered, time.GetUtcNow()) };
    }

    /// <summary>The origins whose app did not answer its last read, that read not older than <see cref="Stale"/>; an origin not read yet is not in it.</summary>
    public IReadOnlySet<string> Silent()
    {
        Dictionary<string, (bool Answered, DateTimeOffset At)> snapshot;
        lock (_gate) snapshot = _reach;
        var now = time.GetUtcNow();
        return snapshot.Where(e => !e.Value.Answered && now - e.Value.At <= Stale).Select(e => e.Key).ToHashSet(StringComparer.OrdinalIgnoreCase);
    }

    public void Set(string origin, JsonElement widgets)
    {
        lock (_gate) _byOrigin = new Dictionary<string, (JsonElement, DateTimeOffset)>(_byOrigin, StringComparer.OrdinalIgnoreCase) { [origin] = (widgets, time.GetUtcNow()) };
    }

    private void Forget(IReadOnlyCollection<string> keep)
    {
        lock (_gate)
        {
            _byOrigin = _byOrigin.Where(e => keep.Contains(e.Key, StringComparer.OrdinalIgnoreCase)).ToDictionary(e => e.Key, e => e.Value, StringComparer.OrdinalIgnoreCase);
            _reach = _reach.Where(e => keep.Contains(e.Key, StringComparer.OrdinalIgnoreCase)).ToDictionary(e => e.Key, e => e.Value, StringComparer.OrdinalIgnoreCase);
            _old = _old.Where(o => keep.Contains(o, StringComparer.OrdinalIgnoreCase)).ToHashSet(StringComparer.OrdinalIgnoreCase);
        }
    }

    /// <summary>Reads the widgets of every origin of <paramref name="origins"/>, forgets the apps that are not on the list any more.</summary>
    public async Task RefreshAsync(AboutClient client, IReadOnlyList<string> origins, CancellationToken ct)
    {
        Forget(origins);
        foreach (var origin in origins)
        {
            var about = await client.DeskAboutAsync(origin, ct);
            Reached(origin, about is not null);
            if (about is not { } a) continue;
            Set(origin, a.Widgets);
            lock (_gate) _old = a.TooOld ? new HashSet<string>(_old, _old.Comparer) { origin } : new HashSet<string>(_old.Where(o => !o.Equals(origin, StringComparison.OrdinalIgnoreCase)), _old.Comparer);
        }
    }

    /// <summary>The widgets of the apps in <paramref name="apps"/> (the person's tiles) whose origin is in <paramref name="framed"/>.</summary>
    public IReadOnlyList<WidgetEntry> Entries(IReadOnlyList<AppEntry> apps, IReadOnlyCollection<string> framed, string language)
    {
        Dictionary<string, (JsonElement Widgets, DateTimeOffset At)> snapshot;
        lock (_gate) snapshot = _byOrigin;
        var now = time.GetUtcNow();
        var list = new List<WidgetEntry>();
        foreach (var app in apps)
        {
            if (DeskFrames.OriginOf(app.Href) is not { } origin || !framed.Contains(origin) || app.Href.StartsWith('/')) continue;
            if (!snapshot.TryGetValue(origin, out var known) || now - known.At > Stale) continue;
            list.AddRange(WidgetCatalog.FromAbout(app.Id, app.Name, origin, known.Widgets, language));
        }
        return list;
    }
}

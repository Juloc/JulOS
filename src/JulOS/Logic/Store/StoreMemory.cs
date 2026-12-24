using Base.Service;
using Base.Ui;

namespace JulOS.Store;

/// <summary>
/// What the store keeps in memory (decision 150): how many updates the last read of the docker app's list found (the count beside "Installed" in the menu; the shell asks it on every page, so it reads nothing) and the apps "Update all" still has to roll out, one after
/// another (the docker app runs one job at a time). Both are lost at a restart: the count comes back with the next look at the store, a queued update has to be pressed again.
/// </summary>
public sealed class StoreMemory(TimeProvider? clock = null) : IMenuBadges
{
    /// <summary>The name "Update all" is refused under.</summary>
    public const string All = "*";

    /// <summary>How long a refused start is said on its key.</summary>
    private static readonly TimeSpan Said = TimeSpan.FromMinutes(10);

    private readonly TimeProvider _clock = clock ?? TimeProvider.System;
    private readonly Dictionary<string, (string Key, DateTimeOffset At)> _refused = new(StringComparer.Ordinal);
    private IReadOnlyList<string> _batch = [];
    private readonly object _gate = new();
    private readonly Queue<(Guid User, string Name, string? Address, string App)> _queue = new();
    private volatile int _updates;

    private readonly System.Collections.Concurrent.ConcurrentDictionary<string, AppSummary> _names = new(StringComparer.Ordinal);

    /// <summary>The names per language of the docker app's last list, for a part that reads one job alone and must not say another name than its page.</summary>
    public void Remember(string app, AppSummary? labels)
    {
        if (labels is null) _names.TryRemove(app, out _);
        else if (_names.Count < 1000 || _names.ContainsKey(app)) _names[app] = labels;
    }

    public AppSummary? NamesOf(string app) => _names.GetValueOrDefault(app);

    public int Updates { get => _updates; set => _updates = value; }

    public DateTimeOffset Now => _clock.GetUtcNow();

    public IReadOnlyList<string> Waiting { get { lock (_gate) return [.. _queue.Select(q => q.App)]; } }

    /// <summary>The apps of the running "Update all" (the first one too), for its "3 of 7".</summary>
    public IReadOnlyList<string> Batch { get { lock (_gate) return _batch; } }

    public void Began(IEnumerable<string> apps) { lock (_gate) _batch = [.. apps]; }

    /// <summary>A start that was refused, as the key of the app says it: <paramref name="textKey"/> is a text of JulOS, never a word of a server.</summary>
    public void Refuse(string app, string textKey) { lock (_gate) if (_refused.Count < 200 || _refused.ContainsKey(app)) _refused[app] = (textKey, _clock.GetUtcNow()); }

    public void Unrefuse(string app) { lock (_gate) _refused.Remove(app); }

    public IReadOnlyDictionary<string, string> Refusals()
    {
        lock (_gate) return _refused.Where(x => _clock.GetUtcNow() - x.Value.At < Said).ToDictionary(x => x.Key, x => x.Value.Key, StringComparer.Ordinal);
    }

    public void Enqueue(Guid user, string name, string? address, IEnumerable<string> apps)
    {
        lock (_gate)
            foreach (var app in apps)
                if (!_queue.Any(q => q.App == app)) _queue.Enqueue((user, name, address, app));
    }

    public (Guid User, string Name, string? Address, string App)? Next() { lock (_gate) return _queue.Count > 0 ? _queue.Peek() : null; }

    public void Clear() { lock (_gate) _queue.Clear(); }

    public void Done(string app)
    {
        lock (_gate)
            if (_queue.Count > 0 && _queue.Peek().App == app) _queue.Dequeue();
    }

    public MenuBadge For(Place place, Caller caller) => place.Path == "/store/installed" ? MenuBadge.Of(_updates, MenuBadgeTone.Accent) : MenuBadge.None;          // only at "Installed", never at "Store" too
}

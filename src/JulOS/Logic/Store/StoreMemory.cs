using Base.Service;
using Base.Ui;

namespace JulOS.Store;

/// <summary>
/// What the store keeps in memory (decision 150): how many updates the last read of the docker app's list found (the count beside "Installed" in the menu; the shell asks it on every page, so it reads nothing) and the apps "Update all" still has to roll out, one after
/// another (the docker app runs one job at a time). Both are lost at a restart: the count comes back with the next look at the store, a queued update has to be pressed again.
/// </summary>
public sealed class StoreMemory : IMenuBadges
{
    private readonly object _gate = new();
    private readonly Queue<(Guid User, string Name, string? Address, string App)> _queue = new();
    private volatile int _updates;

    public int Updates { get => _updates; set => _updates = value; }

    public IReadOnlyList<string> Waiting { get { lock (_gate) return [.. _queue.Select(q => q.App)]; } }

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

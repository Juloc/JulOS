using System.Collections.Concurrent;

namespace JulOS.Hosts;

/// <summary>A plain limit by count (moved from the old <c>HitCounter</c>): at most N calls per key in a time window, in memory. The agent's doors use it per address (a wrong try at the enrolment costs a 50-bit code, so the tries are few).</summary>
public sealed class Hits(TimeProvider time)
{
    private readonly ConcurrentDictionary<string, Queue<DateTimeOffset>> _hits = new();

    public bool Allow(string key, int max, TimeSpan window)
    {
        var now = time.GetUtcNow();
        var q = _hits.GetOrAdd(key, _ => new Queue<DateTimeOffset>());
        lock (q)
        {
            while (q.Count > 0 && now - q.Peek() >= window) q.Dequeue();
            if (q.Count >= max) return false;
            q.Enqueue(now);
            return true;
        }
    }

    /// <summary>Forgets keys without recent calls (the worker of the host calls it now and then, so the memory stays small).</summary>
    public void Sweep(TimeSpan window)
    {
        var now = time.GetUtcNow();
        foreach (var (key, q) in _hits)
            lock (q) { if (q.Count == 0 || now - q.Last() >= window) _hits.TryRemove(key, out _); }
    }
}

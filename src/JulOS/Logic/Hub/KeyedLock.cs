using System.Collections.Concurrent;

namespace JulOS.Hub;

/// <summary>
/// One lock per key in memory: whoever wants the same key at the same moment waits here, holding nothing else. When a code of the sign-in centre is redeemed (<see cref="IssuerExchange"/>), every simultaneous presentation of the same code
/// used to wait in the database on the row lock and held a connection of the pool meanwhile: many at once (a fault of the app, or an attack with a valid secret) emptied the pool and the requests of other people failed. The database stays the final
/// safeguard (the row is used up atomically, also with several servers); this lock only keeps the waiting out of the pool.
/// </summary>
public sealed class KeyedLock
{
    private sealed class Entry { public readonly SemaphoreSlim Gate = new(1, 1); public int Users; }
    private readonly ConcurrentDictionary<string, Entry> _entries = new();

    /// <summary>Waits until the key is free and gives a token whose disposal frees it again.</summary>
    public async Task<IDisposable> AcquireAsync(string key, CancellationToken ct = default)
    {
        Entry entry;
        while (true)
        {
            entry = _entries.GetOrAdd(key, _ => new Entry());
            lock (entry)
            {
                if (entry.Users >= 0) { entry.Users++; break; }          // an orphaned entry (just removed): make a new one
            }
            _entries.TryRemove(new KeyValuePair<string, Entry>(key, entry));
        }
        try { await entry.Gate.WaitAsync(ct).ConfigureAwait(false); }
        catch { Leave(key, entry); throw; }
        return new Releaser(this, key, entry);
    }

    /// <summary>How many keys are in use right now (for tests: 0 at the end).</summary>
    public int InUse => _entries.Count;

    private void Leave(string key, Entry entry)
    {
        lock (entry)
        {
            entry.Users--;
            if (entry.Users == 0) { entry.Users = -1; _entries.TryRemove(new KeyValuePair<string, Entry>(key, entry)); }
        }
    }

    private sealed class Releaser(KeyedLock owner, string key, Entry entry) : IDisposable
    {
        private int _done;
        public void Dispose()
        {
            if (Interlocked.Exchange(ref _done, 1) != 0) return;
            entry.Gate.Release();
            owner.Leave(key, entry);
        }
    }
}

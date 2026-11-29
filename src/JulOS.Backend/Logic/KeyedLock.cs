using System.Collections.Concurrent;

namespace JulOS.Backend.Logic;

/// <summary>
/// Eine Sperre je Schlüssel im Speicher: wer denselben Schlüssel gleichzeitig will, wartet hier, ohne etwas anderes zu halten. Beim Einlösen eines OIDC-Codes (<see cref="Services.OidcService"/>)
/// wartete früher jede gleichzeitige Vorlage desselben Codes in der Datenbank auf die Zeilensperre und hielt dabei eine Verbindung aus dem Pool: viele gleichzeitige Vorlagen (ein
/// Fehler der App oder ein Angriff mit gültigem Geheimnis) leerten den Pool, und die Anfragen anderer Benutzer scheiterten mit 500 (so auch der Test mit 15 gleichzeitigen Vorlagen
/// unter Last). Die Datenbank bleibt die endgültige Sicherung (die Zeile wird atomar verbraucht, auch bei mehreren Servern); diese Sperre hält nur das Warten aus dem Pool heraus.
/// </summary>
public sealed class KeyedLock
{
    private sealed class Entry { public readonly SemaphoreSlim Gate = new(1, 1); public int Users; }
    private readonly ConcurrentDictionary<string, Entry> _entries = new();

    /// <summary>Wartet, bis der Schlüssel frei ist, und gibt eine Marke zurück, deren Freigabe ihn wieder frei gibt.</summary>
    public async Task<IDisposable> AcquireAsync(string key, CancellationToken ct = default)
    {
        Entry entry;
        while (true)
        {
            entry = _entries.GetOrAdd(key, _ => new Entry());
            lock (entry)
            {
                if (entry.Users >= 0) { entry.Users++; break; }          // eine verwaiste Marke (gerade entfernt): neu anlegen
            }
            _entries.TryRemove(new KeyValuePair<string, Entry>(key, entry));
        }
        try { await entry.Gate.WaitAsync(ct).ConfigureAwait(false); }
        catch { Leave(key, entry); throw; }
        return new Releaser(this, key, entry);
    }

    /// <summary>Wie viele Schlüssel gerade in Gebrauch sind (für Tests: nach dem Ende ist es 0).</summary>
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

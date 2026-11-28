using System.Collections.Concurrent;

namespace JulOS.Integrations.Ssh;

/// <summary>
/// Ein offenes Terminal, wie es das <see cref="SshRelay"/> sieht (docs/MCP-TERMINAL.md): Besitzer, Slot (Benutzer, Verbindung, Fenster des Browsers), Groesse, ein Weg zum Schreiben
/// (derselbe wie die Tasten der Kachel, ein Schreiber je Sitzung) und einer zur Kachel (Nachrichten an den Browser). Ein <see cref="TerminalScreen"/> haengt nur daran, solange
/// das Terminal geteilt ist; sonst liest der Server nichts mit. <see cref="Gone"/> wird ausgeloest, wenn die Verbindung endet (Kachel zu, Abmeldung, Shell beendet, abgeloest).
/// </summary>
public sealed class LiveTerminal
{
    private readonly Func<ReadOnlyMemory<byte>, CancellationToken, Task> _write;
    private readonly Func<byte[], Task> _notify;
    private readonly Action<int, int> _resize;
    private readonly CancellationTokenSource _gone = new();
    private volatile TerminalScreen? _screen;
    private volatile int _cols, _rows;

    public LiveTerminal(Guid owner, string slot, Guid connectionId, string connectionName, int cols, int rows,
        Func<ReadOnlyMemory<byte>, CancellationToken, Task> write, Func<byte[], Task> notify, Action<int, int> resize)
    {
        Owner = owner; Slot = slot; ConnectionId = connectionId; ConnectionName = connectionName;
        _cols = cols; _rows = rows; _write = write; _notify = notify; _resize = resize;
    }

    public Guid Owner { get; }
    public string Slot { get; }
    public Guid ConnectionId { get; }
    public string ConnectionName { get; }
    public int Cols => _cols;
    public int Rows => _rows;
    public TerminalScreen? Screen => _screen;
    public CancellationToken Gone => _gone.Token;
    public bool IsGone => _gone.IsCancellationRequested;

    /// <summary>
    /// Haengt einen frischen Bildschirm an (Beginn des Teilens). Der Bildschirm sieht nur, was ab jetzt kommt: darum wird das Programm einmal kurz um eine Zeile verkleinert und
    /// wieder vergroessert (SIGWINCH), dann zeichnen Vollbildprogramme wie htop oder vim alles neu und die Shell ihre Zeile. In der Kachel flackert das einmal.
    /// </summary>
    public TerminalScreen StartScreen(TimeSpan? nudgeDelay = null)
    {
        var screen = new TerminalScreen(_cols, _rows);
        _screen = screen;
        _ = NudgeAsync(nudgeDelay ?? TimeSpan.FromMilliseconds(250));
        return screen;
    }

    public void StopScreen() => _screen = null;

    private async Task NudgeAsync(TimeSpan delay)
    {
        try
        {
            var (cols, rows) = (_cols, _rows);
            _resize(cols, rows > SshProtocol.MinRows ? rows - 1 : rows + 1);
            await Task.Delay(delay, Gone).ConfigureAwait(false);        // dazwischen eine Pause: ein Programm, das beide Signale zusammen sieht, saehe keine Aenderung
            _resize(_cols, _rows);
        }
        catch (Exception e) when (e is OperationCanceledException or ObjectDisposedException or InvalidOperationException or IOException) { /* die Verbindung endet ohnehin */ }
    }

    /// <summary>Tippt fuer den Agenten: dieselbe Leitung wie die Tasten der Kachel (eine Schreibsperre je Sitzung, nie zwei Eingaben ineinander).</summary>
    public Task WriteAsync(ReadOnlyMemory<byte> data, CancellationToken ct) => IsGone ? Task.CompletedTask : _write(data, ct);

    /// <summary>Eine Nachricht an die Kachel (zum Beispiel "geteilt" oder "Teilen beendet"); geht sie nicht mehr, ist die Kachel ohnehin weg.</summary>
    public async Task NotifyAsync(byte[] message)
    {
        if (IsGone) return;
        // hoechstens 3 s: ein Browser, der nicht mehr liest, darf das Ende eines Teilens (zum Beispiel beim Abmelden) nicht aufhalten
        try { await _notify(message).WaitAsync(TimeSpan.FromSeconds(3)).ConfigureAwait(false); }
        catch (Exception e) when (e is OperationCanceledException or TimeoutException or System.Net.WebSockets.WebSocketException or ObjectDisposedException or InvalidOperationException) { /* Kachel weg */ }
    }

    internal void Feed(ReadOnlySpan<byte> data) => _screen?.Feed(data);

    internal void Resized(int cols, int rows)
    {
        _cols = cols; _rows = rows;
        _screen?.Resize(cols, rows);
    }

    internal void End()
    {
        _screen = null;
        try { _gone.Cancel(); }
        catch (AggregateException) { /* ein Rueckruf ist gescheitert; das Ende gilt trotzdem */ }
    }
}

/// <summary>Die offenen Terminals aller Benutzer, je Slot hoechstens eines (das neueste). Nur der Server fragt hier nach; nichts davon geht an einen Browser oder Agenten.</summary>
public sealed class LiveTerminals
{
    private readonly ConcurrentDictionary<string, LiveTerminal> _open = new();

    private static string Key(Guid owner, string slot) => owner + "|" + slot;

    public LiveTerminal? Find(Guid owner, string slot) => _open.TryGetValue(Key(owner, slot), out var t) && !t.IsGone ? t : null;

    internal void Add(LiveTerminal t) => _open[Key(t.Owner, t.Slot)] = t;

    internal void Remove(LiveTerminal t) => _open.TryRemove(new KeyValuePair<string, LiveTerminal>(Key(t.Owner, t.Slot), t));

    public int Count => _open.Count;
}

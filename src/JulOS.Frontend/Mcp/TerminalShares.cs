using System.Collections.Concurrent;
using System.Security.Cryptography;
using JulOS.Backend.Data;
using JulOS.Integrations.Ssh;

namespace JulOS.Frontend.Mcp;

/// <summary>Ein Terminal, das der Besitzer mit genau einem Zugang teilt. Mark: bis zu welcher Zeile der Agent mit "new" gelesen hat.</summary>
internal sealed class TerminalShare(string id, Guid userId, string userName, Guid appSession, McpClient client, Guid hostId, string hostName, LiveTerminal terminal, TerminalScreen screen, DateTimeOffset since, DateTimeOffset until)
{
    public string Id { get; } = id;
    public Guid UserId { get; } = userId;
    public string UserName { get; } = userName;
    public Guid AppSession { get; } = appSession;
    public Guid ClientId { get; } = client.Id;
    public string ClientName { get; } = client.Name;
    public Guid HostId { get; } = hostId;
    public string HostName { get; } = hostName;
    public LiveTerminal Terminal { get; } = terminal;
    public TerminalScreen Screen { get; } = screen;
    public DateTimeOffset Since { get; } = since;
    public DateTimeOffset Until { get; } = until;
    public long Mark;
    public int Waits;
    public CancellationTokenRegistration OnGone;
}

/// <summary>
/// Die geteilten Terminals (docs/MCP-TERMINAL.md), nur im Speicher: ein Terminal lebt nur so lange wie seine Verbindung, also auch das Teilen. Teilen beginnt nur ueber die Einstellungen
/// des Besitzers (Sitzung, zweiter Faktor) und endet mit dem Knopf, wenn die Kachel oder die Verbindung endet, beim Abmelden, wenn der Zugang gesperrt, geloescht oder sein Host
/// entzogen wird, wenn der Schalter ausgeht und zur gewaehlten Zeit. Jeder Anfang und jedes Ende steht im Sicherheitsverlauf (mcp.terminal.share, mcp.terminal.end) mit Zugang,
/// Verbindung und Grund, nie mit Inhalt. Kein Agent kann etwas hiervon anstossen: die Werkzeuge lesen und tippen nur in einem schon geteilten Terminal.
/// </summary>
internal sealed class TerminalShares(SecurityAuditStore audit, TimeProvider time, ILogger<TerminalShares> log)
{
    public const int MaxPerUser = 4, DefaultMinutes = 60, MaxMinutes = 480;

    private readonly ConcurrentDictionary<string, TerminalShare> _shares = new();

    /// <summary>Kennung fuer den Agenten: kurz, zufaellig, ohne Bezug zu Verbindung oder Benutzer.</summary>
    private static string NewId() => "term_" + Convert.ToHexString(RandomNumberGenerator.GetBytes(6)).ToLowerInvariant();

    public IEnumerable<TerminalShare> All => _shares.Values;

    public int CountFor(Guid userId) => _shares.Values.Count(s => s.UserId == userId);

    public TerminalShare? BySlot(LiveTerminal t) => _shares.Values.FirstOrDefault(s => ReferenceEquals(s.Terminal, t));

    /// <summary>Beginnt das Teilen (die Pruefungen hat der Aufrufer gemacht: Sitzung, eigene Verbindung, Zugang mit "read" auf dem Host, Grenze). Null, wenn das Terminal schon geteilt ist.</summary>
    public async Task<TerminalShare?> StartAsync(Guid userId, string userName, Guid appSession, McpClient client, Guid hostId, string hostName, LiveTerminal terminal, int minutes)
    {
        if (BySlot(terminal) is not null || terminal.IsGone) return null;
        var now = time.GetUtcNow();
        var until = now.AddMinutes(Math.Clamp(minutes, 1, MaxMinutes));
        if (client.ExpiresAt is { } end && end < until) until = end;                 // nie laenger als der Zugang selbst gilt
        var share = new TerminalShare(NewId(), userId, userName, appSession, client, hostId, hostName, terminal, terminal.StartScreen(), now, until);
        if (!_shares.TryAdd(share.Id, share)) { terminal.StopScreen(); return null; }
        // Endet die Verbindung (Kachel zu, Abmeldung, Shell beendet), endet das Teilen mit ihr
        share.OnGone = terminal.Gone.Register(() => _ = EndAsync(share, "closed"));
        await Audit(userName, "mcp.terminal.share", $"{client.Name}, {terminal.ConnectionName}, bis {until:yyyy-MM-dd HH:mm} UTC");
        await terminal.NotifyAsync(SshProtocol.Share(share.Id, client.Name, until));
        log.LogWarning("MCP: Terminal {Connection} mit {Client} geteilt (bis {Until:u})", terminal.ConnectionName, client.Name, until);
        return share;
    }

    /// <summary>Beendet ein Teilen (mehrfach aufgerufen: nur das erste Mal zaehlt). Der Bildschirm im Server wird verworfen, die Kachel nimmt die Marke weg.</summary>
    public async Task<bool> EndAsync(TerminalShare share, string reason)
    {
        if (!_shares.TryRemove(new KeyValuePair<string, TerminalShare>(share.Id, share))) return false;
        share.Terminal.StopScreen();
        share.OnGone.Unregister();                    // nicht Dispose: das kann aus dem Rueckruf selbst kommen und wuerde auf sich warten
        await share.Terminal.NotifyAsync(SshProtocol.ShareEnded(share.Id, reason));
        await Audit(share.UserName, "mcp.terminal.end", $"{share.ClientName}, {share.Terminal.ConnectionName}, {reason}");
        log.LogWarning("MCP: Teilen von {Connection} mit {Client} beendet ({Reason})", share.Terminal.ConnectionName, share.ClientName, reason);
        return true;
    }

    public async Task<int> EndWhereAsync(Func<TerminalShare, bool> which, string reason)
    {
        var n = 0;
        foreach (var s in _shares.Values.Where(which).ToList()) if (await EndAsync(s, reason)) n++;
        return n;
    }

    /// <summary>Ein Teilen, das der Zugang sehen darf: es gehoert ihm, und es ist nicht abgelaufen (ein abgelaufenes endet hier sofort).</summary>
    public async Task<TerminalShare?> FindAsync(Guid clientId, string? id)
    {
        if (id is null || !_shares.TryGetValue(id, out var s) || s.ClientId != clientId) return null;       // fremd und unbekannt antworten gleich
        return await LiveAsync(s) ? s : null;
    }

    public async Task<List<TerminalShare>> ForClientAsync(Guid clientId)
    {
        var list = new List<TerminalShare>();
        foreach (var s in _shares.Values.Where(s => s.ClientId == clientId).OrderBy(s => s.Since)) if (await LiveAsync(s)) list.Add(s);
        return list;
    }

    private async Task<bool> LiveAsync(TerminalShare s)
    {
        if (s.Terminal.IsGone) { await EndAsync(s, "closed"); return false; }
        if (s.Until <= time.GetUtcNow()) { await EndAsync(s, "timeout"); return false; }
        return true;
    }

    /// <summary>Laeuft regelmaessig (<see cref="TerminalShareSweeper"/>): beendet, was abgelaufen ist, auch wenn kein Agent mehr fragt (die Marke in der Kachel soll nicht stehen bleiben).</summary>
    public async Task<int> SweepAsync() => await EndWhereAsync(s => s.Terminal.IsGone, "closed") + await EndWhereAsync(s => s.Until <= time.GetUtcNow(), "timeout");

    private async Task Audit(string user, string evt, string detail)
    {
        try { await audit.AddAsync(user, evt, detail, CancellationToken.None); }
        catch (Exception e) when (e is not OutOfMemoryException) { log.LogError(e, "MCP: Sicherheitsverlauf fuer {Event} nicht geschrieben", evt); }
    }
}

/// <summary>Beendet abgelaufene Teilungen alle paar Sekunden.</summary>
internal sealed class TerminalShareSweeper(TerminalShares shares) : BackgroundService
{
    public static readonly TimeSpan Every = TimeSpan.FromSeconds(5);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(Every);
        try { while (await timer.WaitForNextTickAsync(stoppingToken)) await shares.SweepAsync(); }
        catch (OperationCanceledException) { /* Ende des Servers */ }
    }
}

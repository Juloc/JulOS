using System.Collections.Concurrent;
using System.Net.WebSockets;
using Microsoft.Extensions.Logging;

namespace JulOS.Hosts;

/// <summary>
/// (Moved from the old JulOS.) Alle Agenten, die gerade mit dem Server verbunden sind, je Host und Rolle hoechstens einer (ein neuer ersetzt den alten; der Systemdienst "host" und die Sitzung "desktop" sind zwei).
/// Gefunden wird ein Agent nur ueber die Kennung des Hosts und den Benutzer, dem er gehoert: wer die Kennung eines fremden Hosts kennt, bekommt nichts.
/// </summary>
public sealed class AgentLinks(ILogger<AgentLinks> log, TimeProvider time)
{
    /// <summary>Aelter als diese Version spricht der Agent nicht mehr mit diesem Server.</summary>
    public static readonly Version MinAgentVersion = new(0, 3, 0);

    /// <summary>Ab dieser Version nimmt der Agent die Anweisung "update" an; aeltere ignorieren sie (einmal neu einrichten).</summary>
    public static readonly Version MinUpdateVersion = new(0, 4, 0);

    private readonly ConcurrentDictionary<(Guid Host, string Role), AgentLink> _links = new();

    public static bool CanUpdate(string? version) => TryParseVersion(version) is { } v && v >= MinUpdateVersion;

    /// <summary>Ob <paramref name="latest"/> neuer ist als <paramref name="current"/> (beide muessen lesbar sein).</summary>
    public static bool IsNewer(string? latest, string? current) => TryParseVersion(latest) is { } l && TryParseVersion(current) is { } c && l > c;

    public static bool VersionOk(string? version) => TryParseVersion(version) is { } v && v >= MinAgentVersion;

    public static Version? TryParseVersion(string? text)
    {
        if (text is null) return null;
        var end = 0;
        while (end < text.Length && (char.IsAsciiDigit(text[end]) || text[end] == '.')) end++;
        return Version.TryParse(text[..end], out var v) ? v : null;
    }

    /// <summary>Der verbundene Agent dieser Rolle an diesem Host, wenn der Host dem Benutzer gehoert; sonst null.</summary>
    public AgentLink? Get(Guid hostId, Guid userId, string role) => _links.TryGetValue((hostId, role), out var l) && l.UserId == userId ? l : null;

    /// <summary>
    /// The link that answers a request for this path (decision 93): <c>/v1/host/*</c> goes to the host role, every other path to the desktop role; the other link is asked only in the case <see cref="AgentRoute.Pick{T}"/> names (a legacy agent that holds the needed word while the machine has no agent of the wanted role enrolled at all; <paramref name="enrolledRoles"/> are the roles of the machine's rows).
    /// Found by host AND person, so it is that person's agent or none. A desktop role link never gets a <c>/v1/host/*</c> request.
    /// </summary>
    public AgentLink? For(Guid hostId, Guid userId, string path, IReadOnlyCollection<string> enrolledRoles) =>
        AgentRoute.Pick(path, Enrolled(hostId, userId, AgentRoute.Host, enrolledRoles), Enrolled(hostId, userId, AgentRoute.Desktop, enrolledRoles), enrolledRoles, l => l.Caps, l => l.Legacy);

    /// <summary>The link of this role only when the machine still has an agent of that role enrolled: a link of a role whose token is gone is never asked.</summary>
    private AgentLink? Enrolled(Guid hostId, Guid userId, string role, IReadOnlyCollection<string> enrolledRoles) => enrolledRoles.Contains(role) ? Get(hostId, userId, role) : null;

    /// <summary>All connected agents of this machine of this person, the host role first (for the update and the switch, which concern every agent of the machine).</summary>
    public IReadOnlyList<AgentLink> Of(Guid hostId, Guid userId) => [.. AgentRoute.Roles.Select(r => Get(hostId, userId, r)).OfType<AgentLink>()];

    public bool IsOnline(Guid hostId) => AgentRoute.Roles.Any(r => _links.ContainsKey((hostId, r)));

    /// <summary>What the link of this role says about itself, or null when it is not connected.</summary>
    public AgentLinkStatus? Status(Guid hostId, string role) => _links.TryGetValue((hostId, role), out var l) ? new AgentLinkStatus(role, l.Version, l.Platform, l.Hostname, l.Os, l.Since, l.Caps, l.Allow) : null;

    /// <summary>Trennt den Agenten einer Rolle an einem Host (die Rolle wurde neu gekoppelt: ihr alter Token gilt nicht mehr). Der Agent der anderen Rolle bleibt.</summary>
    public void Disconnect(Guid hostId, string role)
    {
        if (_links.TryRemove((hostId, role), out var l)) l.Disconnect();
    }

    /// <summary>Trennt die Agenten eines Hosts, beide Rollen (Agent entfernt, Host geloescht).</summary>
    public void Disconnect(Guid hostId)
    {
        foreach (var role in AgentRoute.Roles)
            if (_links.TryRemove((hostId, role), out var l)) l.Disconnect();
    }

    /// <summary>Atomar: ein vorhandener Link des Platzes wird ersetzt und getrennt, ohne dass ein gleichzeitig eintragender (ein dritter) ueberschrieben und vergessen wird.</summary>
    private void Replace((Guid Host, string Role) key, AgentLink link)
    {
        while (true)
        {
            if (_links.TryGetValue(key, out var old))
            {
                if (_links.TryUpdate(key, link, old)) { old.Disconnect(); return; }
            }
            else if (_links.TryAdd(key, link)) return;
        }
    }

    /// <summary>Wer die Pruefung nicht beantworten kann (Datenbank nicht erreichbar), gilt als nicht gueltig: ein Link ohne bestaetigten Token bleibt nicht stehen, der Agent verbindet sich neu.</summary>
    private async Task<bool> StillValidAsync(Func<Task<bool>> stillValid, Guid hostId)
    {
        try { return await stillValid().ConfigureAwait(false); }
        catch (Exception e) when (e is not OutOfMemoryException)
        {
            log.LogWarning("Agent-Link {Host}: Token konnte nicht erneut geprueft werden ({Type})", hostId, e.GetType().Name);
            return false;
        }
    }

    /// <summary>
    /// Nimmt eine aufgebaute WebSocket-Verbindung entgegen und bedient sie, bis sie endet. <paramref name="touch"/> merkt, was der Agent von sich meldet.
    /// <paramref name="stillValid"/> fragt, nachdem die Verbindung eingetragen ist, ob der Token noch gilt (er wurde vor dem Hello einmal geprueft; der Hello darf bis zu <see cref="AgentLink.HelloTimeout"/> dauern, und in dieser Zeit kann der Agent entfernt oder neu gekoppelt worden sein):
    /// gilt er nicht mehr (oder laesst sich das nicht feststellen), wird die Verbindung wieder entfernt und getrennt.
    /// </summary>
    public async Task RunAsync(WebSocket ws, Guid hostId, Guid userId, string role, bool legacy, string serverVersion, Func<AgentInfo, Task> touch, CancellationToken ct, Func<AgentLink, Task>? connected = null, Func<Task<bool>>? stillValid = null)
    {
        var link = new AgentLink(ws, hostId, userId, role, legacy, log, time.GetUtcNow());
        AgentHello? hello;
        try { hello = await link.HandshakeAsync(VersionOk, serverVersion, ct).ConfigureAwait(false); }
        catch (Exception e) when (e is OperationCanceledException or WebSocketException or IOException or ObjectDisposedException) { link.Disconnect(); return; }
        if (hello is null) return;
        if (!hello.Accepted)
        {
            log.LogWarning("Agent-Link {Host}: Agent {Version} ist zu alt (mindestens {Min}), abgewiesen", hostId, hello.Version ?? "?", MinAgentVersion);
            await touch(hello.Info).ConfigureAwait(false);
            return;
        }

        var key = (hostId, role);
        Replace(key, link);
        log.LogInformation("Agent-Link {Host}: verbunden (Rolle {Role}, Agent {Version}, {Platform})", hostId, role, hello.Version ?? "?", hello.Info.Platform ?? "?");
        if (stillValid is not null && !await StillValidAsync(stillValid, hostId).ConfigureAwait(false))
        {
            _links.TryRemove(new KeyValuePair<(Guid Host, string Role), AgentLink>(key, link));
            link.Disconnect();
            log.LogInformation("Agent-Link {Host}: Token nicht mehr gueltig (Rolle {Role}), getrennt", hostId, role);
            return;
        }
        await touch(hello.Info).ConfigureAwait(false);
        if (connected is not null)
            _ = Task.Run(async () =>
            {
                try { await connected(link).ConfigureAwait(false); }
                catch (Exception e) when (e is not OutOfMemoryException) { log.LogWarning("Agent-Link {Host}: Nachbearbeitung nach dem Verbinden fehlgeschlagen ({Type})", hostId, e.GetType().Name); }
            }, CancellationToken.None);
        try { await link.LoopAsync(ct).ConfigureAwait(false); }
        finally
        {
            // Hat inzwischen eine neue Verbindung desselben Agenten uebernommen (die alte war halbtot), ist es nicht mehr "getrennt": die neue behaelt ihren Zustand
            var current = _links.TryRemove(new KeyValuePair<(Guid Host, string Role), AgentLink>(key, link));
            log.LogInformation("Agent-Link {Host}: getrennt{Replaced}", hostId, current ? "" : " (durch eine neue Verbindung ersetzt)");
            if (current)
                try { await touch(new AgentInfo(null, null)).ConfigureAwait(false); } catch (Exception e) when (e is not OutOfMemoryException) { /* nur Anzeigewert */ }
        }
    }
}

public sealed record AgentLinkStatus(string Role, string? Version, string? Platform, string? Hostname, string? Os, DateTimeOffset Since, IReadOnlyList<string> Caps, IReadOnlyList<string> Allow);

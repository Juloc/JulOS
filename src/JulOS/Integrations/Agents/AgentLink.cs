using System.Buffers;
using System.Collections.Concurrent;
using System.Net.WebSockets;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.Logging;

namespace JulOS.Hosts;

/// <summary>
/// The link of an agent that reported itself from the target machine (WebSocket, moved from the old JulOS unchanged: hello, caps, limits, timeouts; the comments below are the old ones, in German).
/// The server sends only fixed requests (agent API v1, update) and matches every answer by a number; the agent cannot ask the server for anything else.
/// The clipboard transfers (put, pull) are not here: they belong to the apps that take over the machines' work. A link belongs to exactly one host of one person; both ids are fixed when it is made.
/// </summary>
public sealed class AgentLink
{
    public const int MaxFramePayload = 64 * 1024;            // so viel nimmt der Server je Binaerframe hoechstens an
    public const int MaxTextBytes = 1_000_000;               // eine Textnachricht des Agenten (die Antwort selbst hoechstens 600 kB)
    public const int MaxPending = 32;
    public static readonly TimeSpan HelloTimeout = TimeSpan.FromSeconds(10);
    public static readonly TimeSpan IdleTimeout = TimeSpan.FromSeconds(75);   // ein alter Agent meldet sich alle 20 s; ein neuer nennt im hello seinen Takt (hb), dann gelten drei Takte
    public static readonly TimeSpan SendTimeout = TimeSpan.FromSeconds(15);
    public static readonly TimeSpan UpdateTotal = TimeSpan.FromSeconds(60);    // Datei holen, pruefen, ersetzen

    private TimeSpan _idle = IdleTimeout;
    private readonly WebSocket _ws;
    private readonly ILogger _log;
    private readonly SemaphoreSlim _sendLock = new(1, 1);
    private int _updating;
    private readonly ConcurrentDictionary<int, Pending> _pending = new();
    private int _nextId;

    public Guid HostId { get; }
    public Guid UserId { get; }
    /// <summary>The role of the token this link was opened with (<see cref="AgentRoute"/>): the place it takes at its machine. It comes from the database, never from the agent.</summary>
    public string Role { get; }
    /// <summary>The agent's row is legacy: it was enrolled before the roles existed (set by the server, never by the hello). Only such an agent can be asked in place of the other role (<see cref="AgentRoute.Pick{T}"/>).</summary>
    public bool Legacy { get; }
    public string? Version { get; private set; }
    public string? Platform { get; private set; }
    public string? Hostname { get; private set; }
    public string? Os { get; private set; }
    /// <summary>Was der Agent kann (nur bekannte Namen, siehe <see cref="AgentLabels.Caps"/>): "desktop" (Fenster, Programme, Zwischenablage), "host" (beantwortet die Host-Anfragen) und die Host-Faehigkeiten sysinfo, updates, services, docker.
    /// Seit Agent 0.7.0 kann ein Desktop-Agent beides; aeltere Agenten werden aus ihrer Plattform und ihren Faehigkeiten ergaenzt (siehe <see cref="AgentLabels.NormalizeCaps"/>), ein alter Desktop-Agent bleibt bei "desktop".</summary>
    public IReadOnlyList<string> Caps { get; private set; } = [];
    /// <summary>Aktionsarten, die der Agent lokal erlaubt (hello "allow", siehe <see cref="AgentLabels.Rights"/>); Stufe 3.</summary>
    public IReadOnlyList<string> Allow { get; private set; } = [];

    public AgentLink(WebSocket ws, Guid hostId, Guid userId, string role, bool legacy, ILogger log)
    {
        _ws = ws; HostId = hostId; UserId = userId; Role = role; Legacy = legacy; _log = log;
    }

    private sealed class Pending
    {
        public readonly TaskCompletionSource<AgentReply> Done = new(TaskCreationOptions.RunContinuationsAsynchronously);
    }

    // ------------------------------------------------------------------ Aufbau und Empfang

    /// <summary>Wartet auf die Begruessung des Agenten und prueft Version. Gibt null zurueck, wenn der Agent abgelehnt wurde (die Verbindung ist dann schon geschlossen).</summary>
    internal async Task<AgentHello?> HandshakeAsync(Func<string?, bool> versionOk, string serverVersion, CancellationToken ct)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(HelloTimeout);
        var msg = await ReceiveAsync(timeout.Token).ConfigureAwait(false);
        if (msg is not { Text: { } bytes }) { await CloseAsync(WebSocketCloseStatus.ProtocolError, "Begrüßung erwartet").ConfigureAwait(false); return null; }
        string? version, platform, hostname, os;
        IReadOnlyList<string> caps, allow;
        try
        {
            using var doc = JsonDocument.Parse(bytes);
            var root = doc.RootElement;
            if (root.GetProperty("t").GetString() != "hello") throw new JsonException();
            version = root.TryGetProperty("agent", out var v) && v.ValueKind == JsonValueKind.String ? AgentLabels.Clean(v.GetString()) : null;
            platform = root.TryGetProperty("platform", out var p) && p.ValueKind == JsonValueKind.String ? AgentLabels.Clean(p.GetString()) : null;
            hostname = root.TryGetProperty("hostname", out var hn) && hn.ValueKind == JsonValueKind.String ? AgentLabels.CleanText(hn.GetString()) : null;
            os = root.TryGetProperty("os", out var o) && o.ValueKind == JsonValueKind.String ? AgentLabels.CleanText(o.GetString()) : null;
            caps = AgentLabels.NormalizeCaps(platform, AgentLabels.Words(root, "caps", AgentLabels.Caps));
            allow = AgentLabels.Words(root, "allow", AgentLabels.Rights);
            // Takt der Meldungen des Agenten (hb, Sekunden): drei verpasste Takte, mindestens 12 s, und die Leitung gilt als tot (statt erst nach 75 s)
            if (root.TryGetProperty("hb", out var hb) && hb.ValueKind == JsonValueKind.Number && hb.TryGetInt32(out var hbSeconds) && hbSeconds is >= 1 and <= 20)
                _idle = TimeSpan.FromSeconds(Math.Max(12, 3 * hbSeconds));
        }
        catch (Exception e) when (e is JsonException or KeyNotFoundException or InvalidOperationException)
        {
            await CloseAsync(WebSocketCloseStatus.ProtocolError, "Begrüßung ungültig").ConfigureAwait(false);
            return null;
        }
        Version = version; Platform = platform; Hostname = hostname; Os = os; Caps = caps; Allow = allow;
        if (!versionOk(version))
        {
            await TrySendAsync(w => w.WriteString("t", "bye"), w => w.WriteString("reason", "agent_outdated"), ct).ConfigureAwait(false);
            await CloseAsync(WebSocketCloseStatus.PolicyViolation, "Agent zu alt").ConfigureAwait(false);
            return new AgentHello(new AgentInfo(version, platform, hostname, os, caps, allow), false);
        }
        await SendJsonAsync(w => { w.WriteString("t", "welcome"); w.WriteString("server", serverVersion); }, ct).ConfigureAwait(false);
        return new AgentHello(new AgentInfo(version, platform, hostname, os, caps, allow), true);
    }

    internal async Task LoopAsync(CancellationToken ct)
    {
        try
        {
            while (!ct.IsCancellationRequested)
            {
                using var idle = CancellationTokenSource.CreateLinkedTokenSource(ct);
                idle.CancelAfter(_idle);
                var msg = await ReceiveAsync(idle.Token).ConfigureAwait(false);
                if (msg is null) break;
                if (msg.Text is { } text) HandleText(text);
                else HandleBinary(msg.Binary!);
            }
        }
        catch (OperationCanceledException) { /* Leerlauf oder Ende des Servers */ }
        catch (Exception e) when (e is WebSocketException or IOException or ObjectDisposedException or ProtocolViolation or JsonException or KeyNotFoundException or InvalidOperationException or FormatException)
        {
            _log.LogInformation("Agent-Link {Host}: Verbindung beendet ({Reason})", HostId, e is ProtocolViolation ? e.Message : e.GetType().Name);
        }
        finally
        {
            foreach (var (_, p) in _pending) p.Done.TrySetException(new AgentUnavailableException("Agent getrennt."));
            _pending.Clear();
            await CloseAsync(WebSocketCloseStatus.NormalClosure, "Ende").ConfigureAwait(false);
        }
    }

    private sealed class ProtocolViolation(string message) : Exception(message);

    private sealed record Message(byte[]? Text, byte[]? Binary);

    /// <summary>Liest eine ganze Nachricht (hoechstens MaxTextBytes als Text, MaxFramePayload + 4 als Binaer). Null bei Close.</summary>
    private async Task<Message?> ReceiveAsync(CancellationToken ct)
    {
        var buffer = ArrayPool<byte>.Shared.Rent(16 * 1024);
        try
        {
            using var ms = new MemoryStream();
            while (true)
            {
                var r = await _ws.ReceiveAsync(buffer, ct).ConfigureAwait(false);
                if (r.MessageType == WebSocketMessageType.Close) return null;
                ms.Write(buffer, 0, r.Count);
                var limit = r.MessageType == WebSocketMessageType.Text ? MaxTextBytes : MaxFramePayload + 4;
                if (ms.Length > limit) throw new ProtocolViolation("Nachricht zu groß");
                if (r.EndOfMessage) return r.MessageType == WebSocketMessageType.Text ? new Message(ms.ToArray(), null) : new Message(null, ms.ToArray());
            }
        }
        finally { ArrayPool<byte>.Shared.Return(buffer); }
    }

    private void HandleText(byte[] bytes)
    {
        using var doc = JsonDocument.Parse(bytes);
        var root = doc.RootElement;
        switch (root.GetProperty("t").GetString())
        {
            case "hb": return;
            case "res":
            {
                var id = root.GetProperty("id").GetInt32();
                if (!_pending.TryGetValue(id, out var p)) return;           // abgebrochen oder zu spaet
                var status = root.GetProperty("status").GetInt32();
                var json = root.TryGetProperty("body", out var b) ? b.GetRawText() : "{}";
                if (Encoding.UTF8.GetByteCount(json) > AgentLimits.MaxResponseBytes) { p.Done.TrySetException(new AgentUnavailableException("Antwort des Agenten zu groß.") { Failure = AgentFailure.TooLarge }); return; }
                if (status is < 100 or > 599) throw new ProtocolViolation("Status ungültig");
                p.Done.TrySetResult(new AgentReply(status, json));
                return;
            }
            default: return;                                                // Unbekanntes wird ueberlesen (neuere Agenten)
        }
    }

    /// <summary>Binary frames only belong to the clipboard transfers the old JulOS asked for; this server asks for none, so a frame is dropped (a frame of the allowed size is no violation).</summary>
    private static void HandleBinary(byte[] frame) { }

    // ------------------------------------------------------------------ Senden

    private async Task SendAsync(ReadOnlyMemory<byte> data, WebSocketMessageType type, CancellationToken ct)
    {
        await _sendLock.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeout.CancelAfter(SendTimeout);
            try { await _ws.SendAsync(data, type, true, timeout.Token).ConfigureAwait(false); }
            catch (OperationCanceledException) when (!ct.IsCancellationRequested)
            {
                _ws.Abort();                                               // der Agent liest nicht mehr
                throw new AgentUnavailableException("Agent antwortet nicht.");
            }
            catch (Exception e) when (e is WebSocketException or ObjectDisposedException or InvalidOperationException or IOException)
            {
                throw new AgentUnavailableException("Agent nicht erreichbar.", e);
            }
        }
        finally { _sendLock.Release(); }
    }

    private Task SendJsonAsync(Action<Utf8JsonWriter> write, CancellationToken ct)
    {
        var buf = new ArrayBufferWriter<byte>();
        using (var w = new Utf8JsonWriter(buf)) { w.WriteStartObject(); write(w); w.WriteEndObject(); }
        return SendAsync(buf.WrittenMemory, WebSocketMessageType.Text, ct);
    }

    private async Task TrySendAsync(Action<Utf8JsonWriter> a, Action<Utf8JsonWriter> b, CancellationToken ct)
    {
        try { await SendJsonAsync(w => { a(w); b(w); }, ct).ConfigureAwait(false); } catch (AgentUnavailableException) { }
    }

    private async Task CloseAsync(WebSocketCloseStatus status, string text)
    {
        try
        {
            if (_ws.State is WebSocketState.Open or WebSocketState.CloseReceived)
            {
                using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(2));
                await _ws.CloseOutputAsync(status, text, cts.Token).ConfigureAwait(false);
            }
        }
        catch (Exception e) when (e is WebSocketException or OperationCanceledException or ObjectDisposedException or IOException or InvalidOperationException) { _ws.Abort(); }
    }

    /// <summary>Beendet die Verbindung von unserer Seite (Agent entfernt, neuer Agent hat uebernommen).</summary>
    public void Disconnect() { try { _ws.Abort(); } catch (ObjectDisposedException) { } }

    // ------------------------------------------------------------------ Anfragen

    private (int Id, Pending Pending) Register()
    {
        if (_pending.Count >= MaxPending) throw new AgentUnavailableException("Agent is overloaded.");
        var id = Interlocked.Increment(ref _nextId);
        var p = new Pending();
        _pending[id] = p;
        return (id, p);
    }

    /// <summary>Eine Anfrage der Agent-API v1; Pfad und Inhalt kommen vom Server, nie vom Browser frei.</summary>
    public async Task<AgentReply> RequestAsync(HttpMethod method, string path, string? jsonBody, TimeSpan timeout, CancellationToken ct)
    {
        var (id, p) = Register();
        try
        {
            using var limit = CancellationTokenSource.CreateLinkedTokenSource(ct);
            limit.CancelAfter(timeout);
            await SendJsonAsync(w =>
            {
                w.WriteString("t", "req"); w.WriteNumber("id", id); w.WriteString("method", method.Method); w.WriteString("path", path);
                if (jsonBody is not null) { w.WritePropertyName("body"); using var d = JsonDocument.Parse(jsonBody); d.RootElement.WriteTo(w); }
            }, limit.Token).ConfigureAwait(false);
            return await p.Done.Task.WaitAsync(limit.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested) { throw new AgentUnavailableException("Zeitüberschreitung beim Agenten.") { Failure = AgentFailure.Timeout }; }
        finally { _pending.TryRemove(id, out _); }
    }

    /// <summary>
    /// Bittet den Agenten, sich zu aktualisieren: er holt die Datei selbst von der Adresse seines Servers (<paramref name="path"/> ist nur der feste Pfad, nie eine volle Adresse),
    /// prueft die SHA-256-Summe und ersetzt sich. Die Antwort kommt, bevor er neu startet (200) oder mit dem Grund der Ablehnung; danach reisst die Verbindung kurz ab und der Agent
    /// meldet sich mit der neuen Version. Hoechstens eine Aktualisierung gleichzeitig.
    /// </summary>
    public async Task<AgentReply> UpdateAsync(string path, string sha256, string version, CancellationToken ct)
    {
        if (Interlocked.CompareExchange(ref _updating, 1, 0) != 0) return new AgentReply(409, """{"error":"Eine Aktualisierung läuft schon."}""");
        var (id, p) = Register();
        try
        {
            using var limit = CancellationTokenSource.CreateLinkedTokenSource(ct);
            limit.CancelAfter(UpdateTotal);
            await SendJsonAsync(w => { w.WriteString("t", "update"); w.WriteNumber("id", id); w.WriteString("path", path); w.WriteString("sha256", sha256); w.WriteString("version", version); }, limit.Token).ConfigureAwait(false);
            return await p.Done.Task.WaitAsync(limit.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested) { throw new AgentUnavailableException("Zeitüberschreitung beim Agenten.") { Failure = AgentFailure.Timeout }; }
        finally { _pending.TryRemove(id, out _); Volatile.Write(ref _updating, 0); }
    }
}

/// <summary>Was ein Agent von sich meldet (reine Anzeigewerte, jeder darf fehlen).</summary>
public sealed record AgentInfo(string? Version, string? Platform, string? Hostname = null, string? Os = null, IReadOnlyList<string>? Caps = null, IReadOnlyList<string>? Allow = null);

internal sealed record AgentHello(AgentInfo Info, bool Accepted)
{
    public string? Version => Info.Version;
}

public static class AgentLabels
{
    /// <summary>Die Faehigkeiten, die ein Agent melden darf (docs/HOST-AGENT.md): "desktop" und "host" sind die zwei Gruppen, die naechsten vier die Lese-Faehigkeiten der Host-Gruppe, "wol" das Wecken anderer Rechner (Agent 0.14.1). Andere Woerter im hello werden verworfen.</summary>
    public static readonly string[] Caps = ["desktop", "host", "sysinfo", "updates", "services", "docker", "wol"];

    /// <summary>Die Lese-Faehigkeiten der Host-Gruppe (je ein fester Pfad /v1/host/...).</summary>
    public static readonly string[] HostCaps = ["sysinfo", "updates", "services", "docker"];

    /// <summary>
    /// Ergaenzt die gemeldeten Woerter fuer Agenten vor 0.7.0, damit die Oberflaeche einheitlich nach Woertern fragen kann: "host", sobald eine Lese-Faehigkeit da ist (ein Host-Agent 0.5/0.6),
    /// "desktop", wenn die Plattform keinen Host-Agenten ohne Desktop meint (ein alter Desktop-Agent meldet gar keine Woerter). Die Reihenfolge ist die von <see cref="Caps"/>.
    /// </summary>
    public static IReadOnlyList<string> NormalizeCaps(string? platform, IReadOnlyList<string> reported)
    {
        var set = new HashSet<string>(reported, StringComparer.Ordinal);
        if (set.Overlaps(HostCaps)) set.Add("host");
        if (KindOf(platform) == "desktop") set.Add("desktop");
        return [.. Caps.Where(set.Contains)];
    }

    /// <summary>Die lokalen Rechte (Aktionsarten), die ein Agent melden darf (dieselben Woerter wie AgentControl.Rights).</summary>
    public static readonly string[] Rights = ["updates", "reboot", "services", "docker", "logs", "disks", "files-root", "wol"];

    /// <summary>Eine Liste von Woertern aus dem hello: nur aus <paramref name="allowed"/>, ohne Doppelte, in der Reihenfolge der Erlaubnisliste. Alles Falsche gibt eine leere Liste.</summary>
    public static IReadOnlyList<string> Words(JsonElement root, string name, string[] allowed)
    {
        if (!root.TryGetProperty(name, out var list) || list.ValueKind != JsonValueKind.Array) return [];
        var seen = new HashSet<string>(StringComparer.Ordinal);
        var n = 0;
        foreach (var item in list.EnumerateArray())
        {
            if (++n > 32) break;
            if (item.ValueKind == JsonValueKind.String && item.GetString() is { } w && allowed.Contains(w)) seen.Add(w);
        }
        return [.. allowed.Where(seen.Contains)];
    }

    /// <summary>'host' fuer einen Agenten ohne Desktop (Plattform "linux-host"), sonst 'desktop'.</summary>
    public static string KindOf(string? platform) => platform is not null && platform.EndsWith("-host", StringComparison.Ordinal) ? "host" : "desktop";

    /// <summary>Anzeigewerte, die der Agent meldet: kurz, nur harmlose Zeichen, sonst null.</summary>
    public static string? Clean(string? s, int max = 32)
    {
        if (string.IsNullOrWhiteSpace(s)) return null;
        s = s.Trim();
        return s.Length <= max && s.All(c => char.IsAsciiLetterOrDigit(c) || c is '.' or '-' or '_' or '+' or ' ') ? s : null;
    }

    /// <summary>Freier Anzeigetext, den der Agent meldet (Rechnername, Betriebssystem): hoechstens 64 Zeichen aus Buchstaben, Ziffern, Leerzeichen und . - _ + / ( ) ,. Alles andere gilt als unbrauchbar, nicht als zu kuerzen.</summary>
    public static string? CleanText(string? s, int max = 64)
    {
        if (string.IsNullOrWhiteSpace(s)) return null;
        s = s.Trim();
        return s.Length <= max && s.All(c => char.IsAsciiLetterOrDigit(c) || c is '.' or '-' or '_' or '+' or ' ' or '/' or '(' or ')' or ',') ? s : null;
    }
}

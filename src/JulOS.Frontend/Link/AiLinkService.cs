using System.Collections.Concurrent;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using JulOS.Backend.Data;
using JulOS.Backend.Logic;
using JulOS.Backend.Services;

namespace JulOS.Frontend.Link;

/// <summary>Die Verbindung zur KI-App, wie sie gespeichert ist: Adressen, ob das lokale Netz erlaubt ist, der Schluessel (verschluesselt) und wann.</summary>
internal sealed record AiLinkConfig(string Public, string? Inner, bool Private, string SealedKey, DateTimeOffset LinkedAt);

/// <summary>Ein Fehler beim Sprechen mit der KI-App; der Text ist fuer die Seite (deutsch, ohne Schluessel).</summary>
internal sealed class AiRemoteException(string message) : Exception(message);

/// <summary>
/// Was beim Verbinden mit der KI-App auf dem Server bleibt, bis die Person zurueckkommt: Verifier und Adressen, gebunden an die Sitzung, einmal benutzbar, 10 Minuten. Nur im Speicher (ein Neustart
/// heisst: noch einmal verbinden); nichts davon geht in die Datenbank.
/// </summary>
internal sealed class AiLinkFlows(TimeProvider clock)
{
    public static readonly TimeSpan Lifetime = TimeSpan.FromMinutes(10);
    public sealed record Flow(Guid SessionId, string Verifier, string Public, string? Inner, bool Private, string Return, DateTimeOffset Expires);

    private readonly ConcurrentDictionary<string, Flow> _flows = new();

    public string Start(Guid sessionId, string publicUrl, string? inner, bool priv, string ret, out string verifier)
    {
        var now = clock.GetUtcNow();
        foreach (var (k, v) in _flows) if (v.Expires <= now) _flows.TryRemove(k, out _);
        if (_flows.Count > 200) throw new InvalidOperationException("zu viele offene Verbindungen");
        var state = OidcRules.Base64Url(RandomNumberGenerator.GetBytes(32));
        verifier = OidcRules.Base64Url(RandomNumberGenerator.GetBytes(32));
        _flows[state] = new Flow(sessionId, verifier, publicUrl, inner, priv, ret, now + Lifetime);
        return state;
    }

    /// <summary>Nimmt den Vorgang (einmal): nur mit derselben Sitzung und solange er gilt. Auch ein falscher Versuch verbraucht ihn nicht fuer andere Sitzungen.</summary>
    public Flow? Take(string? state, Guid sessionId)
    {
        if (state is null || !_flows.TryGetValue(state, out var flow) || flow.SessionId != sessionId) return null;
        if (!_flows.TryRemove(state, out _) || flow.Expires <= clock.GetUtcNow()) return null;
        return flow;
    }
}

/// <summary>
/// JulOS und die KI-App (docs/AI-APP-PLAN.md A4, docs/SCOPE-HUB.md Teil e). JulOS ist hier die ANFRAGENDE Seite des gemeinsamen "connect": die Person geht zur KI-App, gibt dort frei, die KI-App liefert einen Schluessel
/// mit dem Recht apps.manage, der nur Eintraege anlegen, aendern und entfernen darf (/api/system/apps). Der Schluessel liegt verschluesselt (SecretBox); er steht nie im Log, nie im Verlauf. Alle Aufrufe an die KI-App gehen
/// ueber den geschuetzten Client der Anmelde-Zentrale (<see cref="OidcHttp"/>: kein Loopback, kein Link-Local, lokales Netz nur mit dem Haken) und nur an https (http nur in der Entwicklung).
/// </summary>
internal sealed class AiLinkService(InstanceSettings settings, SecretBox box, OidcHttp http, OidcIssuer issuer, AiLinkFlows flows, SecurityAuditStore audit, AppLinkStore appLinks, AiAppStore appKeys, TimeProvider clock, ILogger<AiLinkService> log)
{
    public const string SettingKey = "ai.link", ReturnPath = "/settings/ai/link-return";
    /// <summary>The <c>azp</c> of every hub statement for a tool call: the client_id the AI app uses when it connects to apps (base compares it with the client_id of the connect).</summary>
    public const string StatementAzp = "ai";
    private static readonly Guid Bind = new("a14a14a1-4a14-4a14-8a14-a14a14a14a14");        // "zugehoerige Daten" der Verschluesselung: der Schluessel gehoert zu dieser einen Verbindung

    public bool CanSeal => box.Enabled;

    public AiLinkConfig? Config()
    {
        if (settings.GetElement(SettingKey) is not { ValueKind: JsonValueKind.Object } e) return null;
        try { return e.Deserialize(AiLinkJson.Default.AiLinkConfig); } catch (JsonException) { return null; }
    }

    public bool Linked => Config() is not null;

    /// <summary>Whether this origin is the AI app JulOS is linked to (the address in the setting ai.link, compared without case).</summary>
    public bool IsAiApp(string origin) => Config() is { } c && string.Equals(c.Public, origin, StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// Gives the key of the AI app the scope <c>statements</c> (docs/TOOL-STATEMENTS.md), when that app is already connected to JulOS (its app link has the same origin): "KI-App verbinden" can come after the AI app connected. Only that app's key; nothing else changes.
    /// The other order (the AI app connects after JulOS was linked to it) is <see cref="AppLinkService"/>'s.
    /// </summary>
    public async Task GrantStatementsAsync(string publicOrigin, CancellationToken ct)
    {
        if (await appLinks.FindByOriginAsync(publicOrigin, ct) is not { AiAppId: { } id, RevokedAt: null }) return;
        if (await appKeys.GetAsync(id, ct) is not { } key || key.Scopes.Contains("statements")) return;
        await appKeys.SetScopesAsync(id, [.. AiRules.Scopes.Where(sc => sc == "statements" || key.Scopes.Contains(sc))], ct);
    }

    private string? Key(AiLinkConfig c) => box.Decrypt(Convert.FromBase64String(c.SealedKey), Bind);

    private async Task Audit(string user, string evt, string? detail)
    {
        log.LogWarning("KI-App: {Event} von {User}{Detail}", evt, user, detail is null ? "" : ": " + detail);        // nie der Schluessel
        try { await audit.AddAsync(user, evt, detail, CancellationToken.None); } catch (Exception e) { log.LogError(e, "Verlauf der Sicherheit konnte nicht geschrieben werden"); }
    }

    /// <summary>Eine Adresse der KI-App: nur der Ursprung (https, http nur fuer die Entwicklung), geprueft wie die Adresse fuer das Abmelden im Hintergrund. null: in Ordnung.</summary>
    public string? AddressProblem(string? value, bool allowPrivate, string label, bool inner = false)
    {
        if (string.IsNullOrWhiteSpace(value)) return label + ": fehlt.";
        var v = value.Trim().TrimEnd('/');
        // die innere Adresse darf http sein (der Name des Containers im Docker-Netz hat kein Zertifikat), aber NUR mit dem Haken fuers lokale Netz und nur, wenn sie ins lokale Netz oder auf diesen Rechner zeigt
        // (eine IP wird hier geprueft, ein Name bei jedem Aufruf nach der Aufloesung); die oeffentliche Adresse bleibt https
        if (inner && v.StartsWith("http://", StringComparison.OrdinalIgnoreCase))
        {
            if (AppLinkRules.OriginOf(v) != v.ToLowerInvariant() || !Uri.TryCreate(v, UriKind.Absolute, out var u) || u.UserInfo.Length > 0) return label + ": nur die Adresse, zum Beispiel http://ai:8080 (ohne Pfad).";
            if (!allowPrivate) return label + ": http nur mit dem Haken „KI-App im lokalen Netz“.";
            if (IPAddress.TryParse(u.Host.Trim('[', ']'), out var ip) && !OidcHttp.InnerAllowed(ip)) return label + ": http nur zu Loopback oder einer Adresse im lokalen Netz, nie öffentlich oder Link-Local.";
            if (!IPAddress.TryParse(u.Host.Trim('[', ']'), out _) && AppLinkRules.IsPublicLookingName(u.Host)) return label + ": http nur zu einem Namen im lokalen Netz (zum Beispiel ai oder ai.local).";
            return null;
        }
        if (AppLinkRules.OriginOf(v) != v.ToLowerInvariant() || OidcRules.UriProblem(v, allowQuery: false) is not null) return label + ": nur die Adresse, zum Beispiel https://ki.example.com (ohne Pfad).";
        return OidcRules.BackchannelProblem(v, issuer.Value, allowPrivate) is { } p ? label + ": " + p : null;
    }

    /// <summary>Der Client fuer die Adresse, an die gesendet wird: ein innerer http-Weg nur ueber den Client fuer das lokale Netz, sonst der geschuetzte Client der Anmelde-Zentrale.</summary>
    private HttpClient ClientFor(string? inner, bool priv) =>
        inner is not null && inner.StartsWith("http://", StringComparison.OrdinalIgnoreCase) ? http.CreateInner() : http.Create(OidcNetPolicy.For(priv, issuer.Value));

    public static string Origin(string v) => v.Trim().TrimEnd('/').ToLowerInvariant();

    // ------------------------------------------------------------------ Verbinden und Trennen

    /// <summary>Beginnt: merkt sich Verifier und Adressen (an die Sitzung gebunden) und gibt die Adresse der KI-App, zu der der Browser geht. Fehlertext oder null.</summary>
    public (string? Location, string? Error) Start(Guid sessionId, string? url, string? inner, bool priv, string julosBase)
    {
        if (!CanSeal) return (null, "Ohne Server-Schlüssel kann JulOS den Schlüssel der KI-App nicht verwahren (JULOS_SECRET_KEY setzen).");
        if (AddressProblem(url, priv, "Adresse") is { } p) return (null, p);
        var innerUrl = string.IsNullOrWhiteSpace(inner) ? null : Origin(inner);
        if (innerUrl is not null && AddressProblem(innerUrl, priv, "Innere Adresse", inner: true) is { } ip) return (null, ip);
        var ret = julosBase.TrimEnd('/') + ReturnPath;
        var state = flows.Start(sessionId, Origin(url!), innerUrl, priv, ret, out var verifier);
        var location = OidcRules.WithQuery(Origin(url!) + "/connect", ("app", "JulOS"), ("return", ret), ("want", "apps.manage"), ("state", state), ("code_challenge", OidcRules.S256(verifier)), ("code_challenge_method", "S256"));
        return (location, null);
    }

    /// <summary>Der Rueckweg: tauscht den Code bei der KI-App gegen den Schluessel und verwahrt ihn. Gibt einen Fehlertext (deutsch) oder null.</summary>
    public async Task<string?> CompleteAsync(string user, AiLinkFlows.Flow flow, string code, CancellationToken ct)
    {
        using var client = ClientFor(flow.Inner, flow.Private);
        client.Timeout = TimeSpan.FromSeconds(10);
        using var request = new HttpRequestMessage(HttpMethod.Post, (flow.Inner ?? flow.Public) + "/api/connect/token")
        { Content = new StringContent(JsonSerializer.Serialize(new LinkTokenRequestOut(code, flow.Verifier, flow.Return), AiLinkJson.Default.LinkTokenRequestOut), Encoding.UTF8, "application/json") };
        try
        {
            using var response = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct);
            var text = await Read(response, ct);
            if (!response.IsSuccessStatusCode) { await Audit(user, "ai.link.failed", $"Austausch abgelehnt ({(int)response.StatusCode})"); return "Die KI-App hat den Code nicht angenommen. Bitte noch einmal verbinden."; }
            using var doc = JsonDocument.Parse(text);
            var key = doc.RootElement.TryGetProperty("key", out var k) && k.ValueKind == JsonValueKind.String ? k.GetString() : null;
            var scopes = doc.RootElement.TryGetProperty("scopes", out var s) && s.ValueKind == JsonValueKind.Array ? s.EnumerateArray().Select(x => x.GetString()).ToArray() : [];
            if (key is not { Length: > 0 and <= 400 } || !scopes.Contains("apps.manage")) { await Audit(user, "ai.link.failed", "Antwort ohne Schlüssel oder ohne apps.manage"); return "Die Antwort der KI-App ist nicht, was erwartet wurde."; }
            var config = new AiLinkConfig(flow.Public, flow.Inner, flow.Private, Convert.ToBase64String(box.Encrypt(key, Bind)), clock.GetUtcNow());
            await settings.SetAsync(SettingKey, JsonSerializer.Serialize(config, AiLinkJson.Default.AiLinkConfig), ct);
            await GrantStatementsAsync(flow.Public, ct);
            await Audit(user, "ai.link", flow.Public);
            return null;
        }
        catch (Exception e) when (e is HttpRequestException or TaskCanceledException or JsonException or IOException)
        {
            await Audit(user, "ai.link.failed", "Austausch nicht erreichbar");
            return "Die KI-App ist beim Austausch nicht erreichbar.";
        }
    }

    /// <summary>Trennen: ruft DELETE /api/connect/me der KI-App (der Schluessel dort wird unbrauchbar) und vergisst den Schluessel hier in jedem Fall. Gibt true, wenn die KI-App erreicht wurde.</summary>
    public async Task<bool> UnlinkAsync(string user, CancellationToken ct)
    {
        var config = Config();
        if (config is null) return true;
        var reached = false;
        if (Key(config) is { } key)
        {
            try { using var r = await SendAsync(config, HttpMethod.Delete, "/api/connect/me", key, null, ct); reached = (int)r.StatusCode is 204 or 401; }
            catch (Exception e) when (e is AiRemoteException) { }
        }
        await settings.DeleteAsync(SettingKey, ct);
        await Audit(user, "ai.unlink", reached ? config.Public : config.Public + " (die KI-App wurde nicht erreicht)");
        return reached;
    }

    // ------------------------------------------------------------------ Eintraege, die in der KI-App noch entfernt werden muessen

    public const string PendingKey = "ai.link.pending";
    private readonly object _pendingLock = new();

    public IReadOnlyList<Guid> Pending() =>
        settings.GetElement(PendingKey) is { ValueKind: JsonValueKind.Array } a ? [.. a.EnumerateArray().Select(e => Guid.TryParse(e.GetString(), out var g) ? g : Guid.Empty).Where(g => g != Guid.Empty)] : [];

    /// <summary>Merkt einen Eintrag vor, der in der KI-App noch entfernt werden muss (die KI-App war nicht erreichbar). Er wird bei jedem naechsten Aufruf und stuendlich erneut versucht, bis es gelingt.</summary>
    public async Task AddPendingAsync(Guid id, CancellationToken ct = default)
    {
        string json;
        lock (_pendingLock) { var all = Pending().ToList(); if (!all.Contains(id)) all.Add(id); json = JsonSerializer.Serialize(all.Select(g => g.ToString())); }
        await settings.SetAsync(PendingKey, json, ct);
    }

    /// <summary>Versucht, jeden vorgemerkten Eintrag zu entfernen. Gelingt es (oder gibt es ihn dort nicht mehr), faellt er aus der Liste. Ohne Verbindung zur KI-App oder ohne Erreichbarkeit bleibt alles stehen. Gibt die Zahl der noch offenen.</summary>
    public async Task<int> RetryPendingAsync(CancellationToken ct = default)
    {
        var all = Pending();
        if (all.Count == 0 || Config() is null) return all.Count;
        var left = new List<Guid>();
        foreach (var id in all)
        {
            try { await DeleteEntryOnceAsync(id, ct); }
            catch (AiRemoteException) { left.Add(id); }
        }
        if (left.Count != all.Count)
        {
            if (left.Count == 0) await settings.DeleteAsync(PendingKey, ct);
            else await settings.SetAsync(PendingKey, JsonSerializer.Serialize(left.Select(g => g.ToString())), ct);
            await Audit("app-link", "ai.pending.removed", $"{all.Count - left.Count} Eintrag/Einträge in der KI-App entfernt, {left.Count} offen");
        }
        return left.Count;
    }

    // ------------------------------------------------------------------ Eintraege in der KI-App (/api/system/apps)

    private async Task<HttpResponseMessage> SendAsync(AiLinkConfig config, HttpMethod method, string path, string key, string? json, CancellationToken ct)
    {
        var client = ClientFor(config.Inner, config.Private);
        client.Timeout = TimeSpan.FromSeconds(10);
        var request = new HttpRequestMessage(method, (config.Inner ?? config.Public) + path);
        request.Headers.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", key);
        if (json is not null) request.Content = new StringContent(json, Encoding.UTF8, "application/json");
        try { return await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct); }
        catch (Exception e) when (e is HttpRequestException or TaskCanceledException) { throw new AiRemoteException("Die KI-App ist nicht erreichbar."); }
    }

    private static async Task<string> Read(HttpResponseMessage r, CancellationToken ct)
    {
        var buffer = new char[64 * 1024];
        using var reader = new StreamReader(await r.Content.ReadAsStreamAsync(ct), Encoding.UTF8);
        var n = await reader.ReadBlockAsync(buffer, ct);
        return new string(buffer, 0, n);
    }

    /// <summary>Legt den Eintrag der App in der KI-App an; gibt seine Kennung und den Schluessel (nur jetzt im Klartext). Ist der Name dort vergeben, wird der naechste Name aus der Liste versucht.</summary>
    public async Task<(Guid Id, string Key, string Base)> CreateEntryAsync(IEnumerable<string> names, string[] allowed, long? daily, long? monthly, CancellationToken ct)
    {
        await TryPendingAsync(ct);
        var config = Config() ?? throw new AiRemoteException("Die KI-App ist nicht verbunden.");
        var key = Key(config) ?? throw new AiRemoteException("Der Schlüssel der KI-App lässt sich nicht lesen. Bitte neu verbinden.");
        foreach (var name in names)
        {
            var body = JsonSerializer.Serialize(new SystemAppOut(name, allowed, daily, monthly, 30, false, ["ai"]), AiLinkJson.Default.SystemAppOut);
            using var r = await SendAsync(config, HttpMethod.Post, "/api/system/apps", key, body, ct);
            if ((int)r.StatusCode == 409) continue;
            if ((int)r.StatusCode == 401 || (int)r.StatusCode == 403) throw new AiRemoteException("Die KI-App lehnt den Schlüssel ab. Bitte die KI-App neu verbinden (Einstellungen, KI).");
            if ((int)r.StatusCode != 201) throw new AiRemoteException($"Die KI-App hat den Eintrag abgelehnt ({(int)r.StatusCode}).");
            using var doc = JsonDocument.Parse(await Read(r, ct));
            var id = doc.RootElement.TryGetProperty("id", out var i) && i.TryGetGuid(out var g) ? g : throw new AiRemoteException("Die Antwort der KI-App ist nicht, was erwartet wurde.");
            var appKey = doc.RootElement.TryGetProperty("key", out var k) && k.GetString() is { Length: > 0 } kk ? kk : throw new AiRemoteException("Die Antwort der KI-App enthält keinen Schlüssel.");
            return (id, appKey, config.Public);
        }
        throw new AiRemoteException("Der Name der App ist bei der KI-App schon vergeben.");
    }

    /// <summary>Benennt einen Eintrag um (ein neuer Eintrag traegt kurz einen Hilfsnamen, solange der alte noch da ist).</summary>
    public async Task RenameEntryAsync(Guid id, string name, string[] allowed, long? daily, long? monthly, CancellationToken ct)
    {
        var config = Config() ?? throw new AiRemoteException("Die KI-App ist nicht verbunden.");
        var key = Key(config) ?? throw new AiRemoteException("Der Schlüssel der KI-App lässt sich nicht lesen.");
        using var r = await SendAsync(config, HttpMethod.Put, "/api/system/apps/" + id, key, JsonSerializer.Serialize(new SystemAppOut(name, allowed, daily, monthly, 30, false, ["ai"]), AiLinkJson.Default.SystemAppOut), ct);
        if ((int)r.StatusCode != 204) throw new AiRemoteException($"Die KI-App hat die Änderung abgelehnt ({(int)r.StatusCode}).");
    }

    /// <summary>Entfernt einen Eintrag in der KI-App. Ein Eintrag, den es dort nicht mehr gibt (404), zaehlt als entfernt.</summary>
    public async Task DeleteEntryAsync(Guid id, CancellationToken ct)
    {
        await TryPendingAsync(ct);
        await DeleteEntryOnceAsync(id, ct);
    }

    /// <summary>Vor dem naechsten Aufruf bei der KI-App noch einmal versuchen, was vorgemerkt ist (ein Fehler dabei stoert den eigentlichen Aufruf nicht).</summary>
    private async Task TryPendingAsync(CancellationToken ct)
    {
        try { await RetryPendingAsync(ct); } catch (Exception e) when (e is AiRemoteException or InvalidOperationException) { }
    }

    private async Task DeleteEntryOnceAsync(Guid id, CancellationToken ct)
    {
        var config = Config() ?? throw new AiRemoteException("Die KI-App ist nicht verbunden.");
        var key = Key(config) ?? throw new AiRemoteException("Der Schlüssel der KI-App lässt sich nicht lesen.");
        using var r = await SendAsync(config, HttpMethod.Delete, "/api/system/apps/" + id, key, null, ct);
        if ((int)r.StatusCode is not (204 or 404)) throw new AiRemoteException($"Die KI-App hat das Entfernen abgelehnt ({(int)r.StatusCode}).");
    }
}

using JulOS.Backend.Modules;

namespace JulOS.Backend.Integrations;

/// <summary>
/// Eine Art von Integration (docker, spaeter proxmox ...). Ein Adapter ist ein Singleton ohne Zustand je Integration ausser Merkzetteln im Speicher.
/// Er baut Anfragen nur aus festen Pfaden und geprueften Werten (der Browser nennt nie einen Pfad, nie ein Ziel) und liefert kleine, benannte Felder, nie die rohe Antwort.
/// Schreiben gibt es nur ueber <see cref="Actions"/> (fest benannt, nie frei); in dieser Version hat noch keine Art welche, <see cref="MaxLevel"/> ist daher read.
/// </summary>
public interface IIntegration
{
    string Kind { get; }
    string Name { get; }
    string Icon { get; }
    AddressSource Address { get; }
    /// <summary>Braucht die Art Zugangsdaten (Token, Passwort)? Dann gelten https und der verschluesselte Speicher; ohne (Docker ueber den Socket-Proxy) gibt es keine Felder dafuer.</summary>
    bool UsesCredentials { get; }
    /// <summary>Die hoechste Stufe, die diese Art kann (Docker heute read). Control darueber gilt wie read.</summary>
    ModuleMode MaxLevel { get; }
    int DefaultIntervalSeconds { get; }
    int DefaultMaxBodyKb { get; }
    /// <summary>true: <see cref="TestAsync"/> muss bestehen, bevor abgefragt wird (beim Einrichten und danach alle 6 Stunden), zum Beispiel der Haertungs-Selbsttest des Socket-Proxys.</summary>
    bool SelfTest { get; }
    IReadOnlyList<ActionDef> Actions { get; }

    /// <summary>Ein Abruf (der Zwischenspeicher davor liegt im Hub): Kennzahlen und Eintraege. Fehler als <see cref="IntegrationException"/> mit festem Code.</summary>
    Task<IntegrationSnapshot> PollAsync(IntegrationContext ctx, CancellationToken ct);

    /// <summary>Die Test-Verbindung: erreichbar, Antwort lesbar, bei <see cref="SelfTest"/> auch die Haertungspruefung. Sendet nur das, was der Adapter dafuer festgelegt hat.</summary>
    Task<IntegrationTest> TestAsync(IntegrationContext ctx, CancellationToken ct);
}

/// <summary>CPU und Speicher eines Eintrags (nur auf Abruf und nur fuer sichtbare Zeilen, weil jeder Abruf dem Ziel Arbeit macht).</summary>
public sealed record ItemStats(string Id, double? CpuPercent, long? MemoryBytes, long? MemoryLimitBytes, double? MemoryPercent);

/// <summary>Optional: Kennzahlen je Eintrag. Die Eintraege kommen aus dem letzten Abruf, nie vom Browser (der nennt nur Ids, die der Server kennt).</summary>
public interface IStatsSource
{
    Task<ItemStats[]> StatsAsync(IntegrationContext ctx, IReadOnlyList<IntegrationItem> items, CancellationToken ct);
}

/// <summary>Die letzten Zeilen eines Protokolls. Wird nie gespeichert und nie an einen Agenten gegeben.</summary>
public sealed record LogTail(string[] Lines, bool Truncated);

/// <summary>Optional: Protokoll eines Eintrags lesen. <see cref="CanLogs"/> sagt, ob dieser Eintrag freigegeben ist (Docker: Label julos.logs=true).</summary>
public interface ILogSource
{
    bool CanLogs(IntegrationItem item, IntegrationSettings settings);
    Task<LogTail> LogsAsync(IntegrationContext ctx, IntegrationItem item, int tail, CancellationToken ct);
}

/// <summary>Ein virtueller Eintrag der Schicht: aus den Servereinstellungen konfiguriert (Caddy, DDNS), ohne Zeile in der Datenbank. Dieselbe Statusanzeige, ihr Verhalten bleibt unveraendert.</summary>
public interface IVirtualIntegration
{
    string Id { get; }
    string Kind { get; }
    string Name { get; }
    string Icon { get; }
    ModuleMode Mode { get; }
    Task<IntegrationSnapshot> PollAsync(TimeProvider time, CancellationToken ct);
}

// ---------- Optionale Faehigkeit "Updates" (docs/INTEGRATIONS.md, M6c) ----------

/// <summary>
/// Ein einzelnes anstehendes Update. Severity: security, important, normal oder unknown. From und To sind Versionen als Text (oder null, wenn die Quelle sie nicht nennt).
/// Source nennt, woher die Angabe stammt (apt, dnf, docker-image, proxmox-apt, homeassistant, dsm, release). Alles Text vom Ziel: kurz geschnitten, nie als Befehl benutzt.
/// </summary>
public sealed record UpdateItem(string Id, string Name, string? From, string? To, string Severity, bool NeedsRestart, string Source);

/// <summary>
/// Die Update-Lage eines Ziels (Rechner, Knoten, Docker-Host, Home-Assistant-Instanz ...), das gemeinsame Datenmodell der Uebersicht: Anzahl, davon Sicherheitsupdates, ob ein Neustart noetig ist,
/// wann zuletzt geprueft wurde und aus welcher Quelle. CanApply sagt nur, ob die Art das Anwenden kann (der Server erlaubt es erst auf Stufe control, mit Bestaetigung und Verlauf).
/// </summary>
public sealed record UpdateInfo(string TargetId, string Target, int Count, int SecurityCount, bool RestartRequired, DateTimeOffset? CheckedAt, string Source, UpdateItem[] Items, bool CanApply);

/// <summary>
/// Optional (lesen): die Updates der Ziele dieser Integration. Eine Art mit mehreren Zielen (ein Proxmox-Cluster mit Knoten) liefert je Ziel einen Eintrag.
/// Der Adapter sendet nur feste Abrufe; das Pruefen ist Lesen und aendert nichts am Ziel.
/// </summary>
public interface IUpdateSource
{
    Task<UpdateInfo[]> UpdatesAsync(IntegrationContext ctx, CancellationToken ct);
}

/// <summary>Fortschritt eines angestossenen Updates: State queued, running, done, failed oder cancelled; Log sind die letzten Zeilen (nie ein Geheimnis); UndoHint ein Hinweis auf den Rueckweg.</summary>
public sealed record UpdateProgress(string OperationId, string State, string[] Log, bool CanCancel, string? UndoHint);

/// <summary>
/// Optional (nur Stufe control, in dieser Version noch von keiner Art gebaut und vom Server nicht freigeschaltet): Updates anstossen. Einzeln (ItemIds) oder alle (null). Der Server verlangt dafuer
/// die Zwei-Schritt-Bestaetigung (einmalige Id), schreibt jeden Versuch in den Verlauf (auch abgelehnte), fragt den Fortschritt ab und bietet Abbrechen, wo das Ziel es kann.
/// Der Zugang "control" wird nur fuer diesen Aufruf geladen. Vorgesehen: Betriebssystem-Pakete ueber den Agenten oder SSH, Docker ueber Dockhand, Proxmox, Home Assistant (update.install).
/// </summary>
public interface IUpdateApplier
{
    ActionDef ApplyAction { get; }
    Task<UpdateProgress> StartAsync(IntegrationContext ctx, string targetId, IReadOnlyList<string>? itemIds, CancellationToken ct);
    Task<UpdateProgress> ProgressAsync(IntegrationContext ctx, string operationId, CancellationToken ct);
    Task<UpdateProgress> CancelAsync(IntegrationContext ctx, string operationId, CancellationToken ct);
}

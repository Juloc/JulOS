using System.Text.Json;
using JulOS.Backend.Modules;

namespace JulOS.Backend.Integrations;

/// <summary>Stufen einer Integration. Es sind dieselben drei wie bei den Modulen (<see cref="ModuleMode"/>): off, read, control.</summary>
public static class IntegrationLevels
{
    public static string Name(ModuleMode m) => ModuleModes.Name(m);

    public static ModuleMode? Parse(string? v) => v?.Trim().ToLowerInvariant() switch { "off" => ModuleMode.Off, "read" => ModuleMode.Read, "control" => ModuleMode.Control, _ => null };

    public static ModuleMode Min(params ModuleMode[] levels) => levels.Min();
}

/// <summary>Woher die Adresse kommt: Env = aus der Umgebung des Servers (JULOS_&lt;ART&gt;_URL, der Browser kann sie nie aendern), Ui = gespeichert beim Einrichten (dann Erlaubnisliste und https-Regel).</summary>
public enum AddressSource { Env, Ui }

/// <summary>Eine gespeicherte Integration (ohne Geheimnisse: HasReadSecret / HasControlSecret sagen nur, ob eines liegt). Options ist JSON-Text.</summary>
public sealed record IntegrationRecord(Guid Id, string Kind, string Name, string Icon, int Sort, string BaseUrl, ModuleMode Level, bool Paused, string SecretFile, string TlsPin,
    string Options, int IntervalSeconds, int TimeoutSeconds, int MaxBodyKb, bool HasReadSecret, bool HasControlSecret)
{
    /// <summary>"http" ohne Verschluesselung ist fuer eine Art mit Zugangsdaten nur mit diesem ausdruecklichen Haken erlaubt (Option plainHttp).</summary>
    public bool PlainHttp => OptionBool("plainHttp");

    public bool OptionBool(string name)
    {
        try { using var d = JsonDocument.Parse(Options); return d.RootElement.ValueKind == JsonValueKind.Object && d.RootElement.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.True; }
        catch (JsonException) { return false; }
    }
}

public sealed record IntegrationAuditEntry(DateTimeOffset At, Guid? UserId, string? UserName, Guid? IntegrationId, string Kind, string Action, string Target, string Trigger, bool Ok, string Outcome, string Detail);

/// <summary>Eine Kennzahl der Kachel. Key ist ein fester Name (die Oberflaeche uebersetzt ihn), Format: plain, bytes, percent, text.</summary>
public sealed record IntegrationMetric(string Key, double? Number, string? Text, string Format);

/// <summary>
/// Ein Eintrag der Liste (Container, Gast, Sensor, ...). Id und Name kommen vom Ziel und sind Text, nie Pfad oder Befehl. Level: ok, warn, bad, idle (Ampel des Eintrags).
/// Fields sind kurze Textwerte je Art (Docker: image, status, health, ports, restarts, logs ...), jede Art nennt die ihren in ihrer Beschreibung.
/// </summary>
public sealed record IntegrationItem(string Id, string Type, string Name, string State, string Level, string? Group, Dictionary<string, string> Fields);

/// <summary>Das Ergebnis eines Abrufs: Zustand (up, degraded, down, unknown), Ampel (ok, warn, bad, idle), Kennzahlen und Eintraege. Info: kurze Angaben des Ziels (Version).</summary>
public sealed record IntegrationSnapshot(string State, string Level, IntegrationMetric[] Metrics, IntegrationItem[] Items, DateTimeOffset CheckedAt, int? Ms, Dictionary<string, string> Info);

/// <summary>Zustand, wie ihn die Oberflaeche bekommt. State zusaetzlich: off (Stufe aus) und paused (Not-Aus). Stale: der letzte gute Stand, der Abruf zuletzt gescheitert (Error nennt den Grund).</summary>
public sealed record IntegrationStatus(string Id, string Kind, string Name, string Level, string State, string Light, bool Stale, bool Paused, DateTimeOffset? CheckedAt, int? Ms,
    string? Error, int? HttpStatus, IntegrationMetric[] Metrics, int ItemCount, Dictionary<string, string> Info, IntegrationHealth Health);

/// <summary>Gesundheit der Anbindung: Fehler in Folge, letzter guter Abruf, naechster Versuch (nach drei Fehlern wartet der Server immer laenger, hoechstens 5 Minuten; "jetzt pruefen" setzt es zurueck).</summary>
public sealed record IntegrationHealth(int Failures, DateTimeOffset? LastOkAt, DateTimeOffset? NextTryAt);

/// <summary>Eine Integration fuer Liste und Konfiguration (nie ein Geheimnis). Source: env (Adresse aus der Umgebung), ui (gespeichert) oder server (virtuell: Caddy, DDNS aus den Servereinstellungen).</summary>
public sealed record IntegrationInfo(string Id, string Kind, string Name, string Icon, bool Virtual, string Source, string BaseUrl, bool PlainHttp, string Level, string EffectiveLevel, string Ceiling,
    bool Paused, bool HasReadSecret, bool HasControlSecret, string SecretFile, bool Pinned, string TlsPin, int IntervalSeconds, int TimeoutSeconds, int MaxBodyKb, bool UsesCredentials, bool CanSelfTest,
    bool LogsOpen, bool Configured);

public sealed record IntegrationConfigRequest(string? Name, string? Icon, string? Level, string? BaseUrl, bool? PlainHttp, string? ReadSecret, string? ControlSecret, string? SecretFile, string? TlsPin,
    int? IntervalSeconds, int? TimeoutSeconds, int? MaxBodyKb);

public sealed record IntegrationCheck(string Name, bool Ok, string? Error);
/// <summary>Ergebnis der Test-Verbindung: jede Pruefung einzeln (Ok oder ein kurzer Fehlercode), Info = was das Ziel von sich nennt (Version).</summary>
public sealed record IntegrationTest(bool Ok, string? Error, IntegrationCheck[] Checks, Dictionary<string, string> Info);

/// <summary>Eine feste, benannte Aktion einer Art (spaeter, Stufe control). Risk: low, medium, high. Undo: der Name der Gegenaktion oder null.</summary>
public sealed record ActionDef(string Name, string Risk, bool NeedsConfirm, bool NeedsTypedName, string? Undo);

/// <summary>Verlauf einer Integration, wie ihn die Oberflaeche bekommt.</summary>
public sealed record IntegrationAuditResponse(IntegrationAuditEntry[] Entries);

/// <summary>Ein fester Fehlercode einer Integration: notAllowed, timeout, refused, tooLarge, status, invalid, auth, tlsChanged, degraded, notConfigured, notHardened, plus busy (zu viele gleichzeitige Abrufe). Nie ein Text des Ziels.</summary>
public sealed class IntegrationException : Exception
{
    public IntegrationException(string code, int? httpStatus = null) : base(code) { Code = code; HttpStatus = httpStatus; }
    public string Code { get; }
    public int? HttpStatus { get; }
}

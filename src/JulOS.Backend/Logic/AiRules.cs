using System.Collections.Concurrent;
using System.Security.Cryptography;
using System.Text;

namespace JulOS.Backend.Logic;

/// <summary>
/// Regeln fuer die Schluessel der Apps der Familie (Tabelle ai_apps, docs/SCOPE-HUB.md Teil e): ein Schluessel, seine Rechte, sein Name. Die KI selbst (Anbieter, Budgets, die API fuer Apps) lebt seit
/// Teil A6 in der KI-App (docs/AI-GATEWAY.md); der Name "Ai" in den Bezeichnern ist ein Erbe: die Tabelle hiess so, solange JulOS die KI selbst bot.
/// </summary>
public static class AiRules
{
    public const string KeyPrefix = "jos_ai_";

    /// <summary>
    /// Was der Schluessel einer App darf: signin (sie meldet sich ueber JulOS an; der Schluessel dient dem Trennen), notify (Meldungen), bindings (noch ohne Weg) und tools (die KI-App ruft das Werkzeug-Tor).
    /// Das Recht "ai" gibt es nicht mehr: die KI einer App laeuft ueber die KI-App; der Haken "KI" beim Verbinden legt dort ihren Eintrag an (app_links.ai_remote_id).
    /// </summary>
    public static readonly string[] Scopes = ["signin", "notify", "bindings", "tools", "statements", "apps.install"];

    public const int MaxNameLength = 60;

    /// <summary>Ein neuer Schluessel: Vorsatz und 256 Zufallsbit (URL-sicher kodiert). Er wird nur einmal angezeigt.</summary>
    public static string NewKey() => KeyPrefix + Convert.ToBase64String(RandomNumberGenerator.GetBytes(32)).TrimEnd('=').Replace('+', '-').Replace('/', '_');

    /// <summary>SHA-256 des Schluessels: nur das wird gespeichert. Der Schluessel hat 256 Bit Zufall, ein schneller Hash genuegt (nichts zu erraten).</summary>
    public static byte[] HashKey(string key) => SHA256.HashData(Encoding.UTF8.GetBytes(key));

    public static string KeyHint(string key) => key.Length <= 4 ? "" : key[^4..];

    /// <summary>Der Schluessel aus "Authorization: Bearer ...", sonst null.</summary>
    public static string? BearerKey(string? header)
    {
        if (header is null || !header.StartsWith("Bearer ", StringComparison.OrdinalIgnoreCase)) return null;
        var key = header[7..].Trim();
        return key.Length is > 0 and <= 200 ? key : null;
    }

    /// <summary>Der Schluessel einer App unter allen gespeicherten Hashes: jeder wird verglichen, ohne frueher aufzuhoeren, damit die Dauer nichts verraet.</summary>
    public static T? Match<T>(byte[] hash, IEnumerable<(byte[] Hash, T Item)> candidates) where T : class
    {
        T? found = null;
        foreach (var (h, item) in candidates)
            if (CryptographicOperations.FixedTimeEquals(hash, h)) found = item;
        return found;
    }

    /// <summary>
    /// Die Grenzen, die beim Verbinden fuer den Eintrag der App in der KI-App gelten (Tokens je Tag und Monat, leer: keine). Die KI-App prueft sie selbst noch einmal; hier fangen sie nur einen Tippfehler ab,
    /// bevor etwas angelegt wird.
    /// </summary>
    public static string? ValidateBudgets(long? daily, long? monthly)
    {
        if (daily is <= 0 || monthly is <= 0) return "Ein Budget muss größer als 0 sein (leer lassen für keine Grenze).";
        return daily is { } d && monthly is { } m && d > m ? "Das Tagesbudget darf nicht größer sein als das Monatsbudget." : null;
    }

    public static string? ValidateName(string? name) =>
        string.IsNullOrWhiteSpace(name) ? "Ein Name fehlt." : name.Trim().Length > MaxNameLength ? $"Der Name darf höchstens {MaxNameLength} Zeichen haben." : name.Any(char.IsControl) ? "Der Name enthält Steuerzeichen." : null;

    /// <summary>Prueft die Rechte einer App: nur bekannte, ohne Doppelte, in fester Reihenfolge. Keine Rechte sind erlaubt (der Schluessel dient dann nur dem Trennen); fehlt die Angabe, ist es ein Fehler.</summary>
    public static (string[]? Scopes, string? Error) ValidateScopes(string[]? input)
    {
        if (input is null) return (null, "Die Rechte fehlen.");
        if (input.Any(s => s is null || !Scopes.Contains(s))) return (null, "Unbekanntes Recht; erlaubt sind signin, notify, bindings, tools, statements und apps.install (statements wird nur dem Schlüssel der KI-App beim Verbinden gegeben, apps.install nur über das Feld install; beide werden hier sonst nicht geändert).");
        return ([.. Scopes.Where(input.Contains)], null);
    }
}

/// <summary>
/// Bremse fuer falsche Schluessel: zaehlt Fehlversuche je Adresse in einem Zeitfenster; ab <see cref="Max"/> wird die Adresse gesperrt, bis das Fenster um ist, und zwar BEVOR ein Schluessel
/// geprueft wird (sonst koennte ein richtiger Treffer trotz Sperre durchgehen und die Grenze waere keine). Auch eine Anfrage ganz ohne Schluessel zaehlt.
/// </summary>
public sealed class AiAuthLimiter(TimeProvider time, int max = 20, TimeSpan? window = null)
{
    public int Max { get; } = max;
    private readonly TimeSpan _window = window ?? TimeSpan.FromMinutes(1);
    private readonly ConcurrentDictionary<string, (DateTimeOffset Start, int Count)> _fails = new();

    public bool Blocked(string client)
    {
        if (!_fails.TryGetValue(client, out var f)) return false;
        if (time.GetUtcNow() - f.Start >= _window) { _fails.TryRemove(client, out _); return false; }
        return f.Count >= Max;
    }

    /// <summary>Wie viele Adressen die Tabelle hoechstens merkt; mehr gleichzeitig falsche Adressen werden nicht mehr einzeln gezaehlt (der Speicher waechst nicht ohne Grenze).</summary>
    public const int MaxTracked = 10_000;
    private DateTimeOffset _lastSweep;

    public int Tracked => _fails.Count;

    public void Fail(string client)
    {
        var now = time.GetUtcNow();
        if (!_fails.ContainsKey(client) && _fails.Count >= MaxTracked)
        {
            // Voll: hoechstens einmal je Fenster aufraeumen (nicht bei jedem Fehlversuch die ganze Tabelle ablaufen), sonst die neue Adresse nicht merken
            if (now - _lastSweep < _window) return;
            _lastSweep = now;
            foreach (var (k, v) in _fails) if (now - v.Start >= _window) _fails.TryRemove(k, out _);
            if (_fails.Count >= MaxTracked) return;
        }
        _fails.AddOrUpdate(client, _ => (now, 1), (_, old) => now - old.Start >= _window ? (now, 1) : (old.Start, old.Count + 1));
    }
}

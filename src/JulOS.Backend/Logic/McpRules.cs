using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace JulOS.Backend.Logic;

/// <summary>Reine Regeln des Zugangs fuer KI-Agenten (docs/MCP.md): Schluessel, Stufen, Eingaben. Ohne Datenbank, einzeln pruefbar. Schluessel pruefen und hashen wie im KI-Gateway (<see cref="AiRules"/>).</summary>
public static class McpRules
{
    public const string KeyPrefix = "jos_mcp_";

    /// <summary>Die einzige Stufe, die Stufe 1 anbietet und beachtet. "none" ist kein Eintrag. Spaeter kommen "propose" und "command" dazu (in der Datenbank erlaubt, hier noch nicht waehlbar und ohne Wirkung).</summary>
    public const string ReadLevel = "read";

    public const int MaxHosts = 100;
    public const int RatePerMinute = 60;
    public const int MaxBody = 64 * 1024;
    /// <summary>So viele Zeichen hat die Antwort eines Werkzeugs hoechstens; was mehr waere, wird nicht gekappt (das ergaebe kaputtes JSON), sondern als Fehler "too_large" gemeldet.</summary>
    public const int MaxAnswerChars = 100_000;
    public const int MaxListItems = 50, DefaultListItems = 20, MaxPackages = 200;

    /// <summary>Geteiltes Terminal (docs/MCP-TERMINAL.md): eigene Grenze von Aufrufen je Minute und Zugang (ein Agent liest und tippt oefter als er Hosts abfragt), Laenge des Textes,
    /// Anzahl der Tasten je Aufruf, laengstes Warten und wie viele Wartende ein Terminal zugleich hat.</summary>
    public const int TerminalRatePerMinute = 120, MaxTerminalText = 4096, MaxTerminalKeys = 64, MaxWaitMs = 60_000, MaxWaitsPerTerminal = 2;

    /// <summary>Ein neuer Schluessel: Vorsatz und 256 Zufallsbit (URL-sicher kodiert). Er wird nur einmal angezeigt.</summary>
    public static string NewKey() => KeyPrefix + Convert.ToBase64String(RandomNumberGenerator.GetBytes(32)).TrimEnd('=').Replace('+', '-').Replace('/', '_');

    /// <summary>
    /// Die Hosts eines Zugangs aus der Eingabe (Host und Stufe): "none" faellt weg, "read" bleibt; jede andere Stufe (auch die kuenftigen) ist in Stufe 1 ein Fehler, nie ein stilles Ergebnis.
    /// Gibt die Liste (Host, Stufe) oder einen Fehlertext zurueck.
    /// </summary>
    public static (Dictionary<Guid, string>? Hosts, string? Error) ValidateHosts(IEnumerable<(Guid Host, string? Level)>? input)
    {
        var map = new Dictionary<Guid, string>();
        foreach (var (host, level) in input ?? [])
        {
            if (level is "none") { map.Remove(host); continue; }
            if (level is not ReadLevel) return (null, "Diese Stufe gibt es noch nicht (none oder read).");
            map[host] = level;
        }
        return map.Count > MaxHosts ? (null, "Zu viele Hosts.") : (map, null);
    }

    /// <summary>Das Enddatum: leer heisst ohne; ein Datum in der Vergangenheit macht keinen Sinn (der Zugang waere von Anfang an abgelaufen).</summary>
    public static string? ValidateExpiry(DateTimeOffset? expiresAt, DateTimeOffset now) => expiresAt is { } e && e <= now ? "Das Enddatum liegt in der Vergangenheit." : null;

    /// <summary>Ein Host aus einem Werkzeug-Aufruf: eine Kennung (GUID) oder der Name; null, wenn nichts zugeordnet werden kann oder der Name mehrdeutig ist (dann Ambiguous).</summary>
    public static (Guid? Host, bool Ambiguous) ResolveHost(string? text, IEnumerable<(Guid Id, string Name)> allowed)
    {
        if (string.IsNullOrWhiteSpace(text) || text.Length > 100) return (null, false);
        var list = allowed.ToList();
        if (Guid.TryParse(text.Trim(), out var id)) return (list.Any(h => h.Id == id) ? id : null, false);
        var byName = list.Where(h => string.Equals(h.Name, text.Trim(), StringComparison.OrdinalIgnoreCase)).ToList();
        return byName.Count == 1 ? (byName[0].Id, false) : (null, byName.Count > 1);
    }
}

/// <summary>
/// Schneidet aus Texten heraus, was wie ein Passwort, Token oder Schluessel aussieht (docs/MCP.md, "What a tool returns"). Die Texte kommen von den Maschinen und nicht von JulOS:
/// Logins und der Schluessel des Servers sind nie Teil einer Antwort, und ein Geheimnis, das ein Host versehentlich in einem Namen oder einer Meldung traegt, soll hier nicht weitergehen.
/// Lieber einmal zu viel als zu wenig: ein Fehlalarm kostet ein Wort, ein Treffer ein Geheimnis.
/// </summary>
public static partial class McpRedact
{
    public const string Mark = "[removed]";

    [GeneratedRegex(@"-----BEGIN [A-Z ]*PRIVATE KEY-----[\s\S]*?(?:-----END [A-Z ]*PRIVATE KEY-----|$)", RegexOptions.None, 200)]
    private static partial Regex PrivateKey();

    // scheme://user:geheim@host -> scheme://user:[removed]@host
    [GeneratedRegex(@"(?<head>\b[A-Za-z][A-Za-z0-9+.-]*://[^\s/@:]+:)[^\s/@]+(?=@)", RegexOptions.None, 200)]
    private static partial Regex UrlLogin();

    [GeneratedRegex(@"\b(?<head>bearer|basic)\s+[A-Za-z0-9._~+/=-]{8,}", RegexOptions.IgnoreCase, 200)]
    private static partial Regex AuthHeader();

    // name=wert, name: wert und "name":"wert", wenn der Name nach Geheimnis klingt. "image:tag" ohne Leerzeichen bleibt unberuehrt (Containerabbilder heissen oft nach Passwoertern).
    [GeneratedRegex(@"(?<head>\b[\w.-]*(?:pass(?:word|wd|phrase)?|pwd|secret|token|api[_-]?key|access[_-]?key|private[_-]?key|credential|authorization)[\w.-]*[""']?(?:\s*=\s*|:\s+|\s*:\s*(?=[""'])))(?<value>""[^""]*""|'[^']*'|[^\s,;&""']+)", RegexOptions.IgnoreCase, 200)]
    private static partial Regex Assignment();

    [GeneratedRegex(@"\b(?:jos_[a-z]+_[A-Za-z0-9_-]{16,}|sk-[A-Za-z0-9_-]{16,}|gh[pousr]_[A-Za-z0-9]{20,}|github_pat_[A-Za-z0-9_]{20,}|xox[abprs]-[A-Za-z0-9-]{10,}|AKIA[0-9A-Z]{16}|AIza[0-9A-Za-z_-]{30,}|eyJ[A-Za-z0-9_-]{8,}\.[A-Za-z0-9_-]{8,}\.[A-Za-z0-9_-]{8,})", RegexOptions.None, 200)]
    private static partial Regex KnownKey();

    [GeneratedRegex(@"(?<![0-9A-Za-z])[0-9A-Fa-f]{32,}(?![0-9A-Za-z])", RegexOptions.None, 200)]
    private static partial Regex LongHex();

    // lange Zeichenfolgen mit Gross- und Kleinbuchstaben und Ziffern gemischt: sieht aus wie ein Schluessel (ein langer Name aus Kleinbuchstaben und Strichen nicht)
    [GeneratedRegex(@"(?<![0-9A-Za-z+/_-])[A-Za-z0-9+/_-]{40,}={0,2}(?![0-9A-Za-z+/_-])", RegexOptions.None, 200)]
    private static partial Regex LongBlob();

    private static bool Mixed(string s) => s.Any(char.IsUpper) && s.Any(char.IsLower) && s.Any(char.IsDigit);

    public static string Clean(string text)
    {
        if (text.Length == 0) return text;
        try
        {
            var s = PrivateKey().Replace(text, Mark);
            s = UrlLogin().Replace(s, m => m.Groups["head"].Value + Mark);
            s = AuthHeader().Replace(s, m => m.Groups["head"].Value + " " + Mark);
            s = Assignment().Replace(s, m => m.Groups["head"].Value + Mark);
            s = KnownKey().Replace(s, Mark);
            s = LongHex().Replace(s, Mark);
            return LongBlob().Replace(s, m => Mixed(m.Value) ? Mark : m.Value);
        }
        catch (RegexMatchTimeoutException) { return Mark; }       // lieber alles weglassen als ungeprueft durchlassen
    }

    /// <summary>
    /// Zeilen eines Terminals (docs/MCP-TERMINAL.md): ein privater Schluessel steht dort ueber viele Zeilen, jede ein eigener Text. Alles zwischen BEGIN und END faellt weg, nicht nur
    /// die erste Zeile; die Anzahl der Zeilen bleibt (die Zeilen eines Bildschirms behalten ihren Platz). Jede Zeile geht danach wie jeder Text durch <see cref="Clean"/>.
    /// </summary>
    public static string[] Lines(IReadOnlyList<string> lines)
    {
        var result = new string[lines.Count];
        var inKey = false;
        for (var i = 0; i < lines.Count; i++)
        {
            var line = lines[i];
            var begin = line.Contains("-----BEGIN", StringComparison.Ordinal) && line.Contains("PRIVATE KEY", StringComparison.Ordinal);
            var end = line.Contains("-----END", StringComparison.Ordinal) && line.Contains("PRIVATE KEY", StringComparison.Ordinal);
            if (inKey) { result[i] = Mark; inKey = !end; continue; }
            result[i] = line;
            inKey = begin && !end;
        }
        return result;
    }

    /// <summary>Kopiert JSON und reinigt jeden Text darin (Werte und Namen; Zahlen und Wahrheitswerte bleiben).</summary>
    public static string Json(JsonElement element)
    {
        using var ms = new MemoryStream();
        using (var w = new Utf8JsonWriter(ms)) Copy(element, w);
        return Encoding.UTF8.GetString(ms.ToArray());
    }

    private static void Copy(JsonElement e, Utf8JsonWriter w)
    {
        switch (e.ValueKind)
        {
            case JsonValueKind.Object:
                w.WriteStartObject();
                foreach (var p in e.EnumerateObject()) { w.WritePropertyName(Clean(p.Name)); Copy(p.Value, w); }
                w.WriteEndObject();
                break;
            case JsonValueKind.Array:
                w.WriteStartArray();
                foreach (var i in e.EnumerateArray()) Copy(i, w);
                w.WriteEndArray();
                break;
            case JsonValueKind.String: w.WriteStringValue(Clean(e.GetString() ?? "")); break;
            default: e.WriteTo(w); break;
        }
    }
}

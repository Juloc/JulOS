using System.Collections.Concurrent;

namespace JulOS.Backend.Logic;

/// <summary>Eine geprueft eingegangene Meldung einer App (docs/SCOPE-HUB.md Teil d): reiner Text, Titel bis 60 und Text bis 200 Zeichen, die Adresse relativ.</summary>
public sealed record NotifyMessage(string Title, string Body, string? Href, Guid? Person, string? Role, string? Dedupe);

/// <summary>Reine Regeln fuer Meldungen von Apps, ohne Datenbank und Uhr (die Uhr kommt von aussen).</summary>
public static class NotifyRules
{
    public const int MaxTitle = 60, MaxBody = 200, MaxHref = 200, MaxDedupe = 100, MaxRole = 64;
    public const int PerAppPerHour = 20, PerPersonPerHour = 5, MaxRecipients = 50;
    public static readonly TimeSpan DedupeWindow = TimeSpan.FromMinutes(30);

    private static bool Printable(string s) => !s.Any(c => char.IsControl(c) && c is not ('\n'));

    /// <summary>Prueft den Aufruf. Gibt die Meldung oder (Code, Text) des Fehlers; person und role schliessen sich aus, genau eines ist noetig.</summary>
    public static (NotifyMessage? Message, string? Code, string? Error) Check(string? title, string? body, string? href, string? person, string? role, string? dedupe)
    {
        var t = title?.Trim();
        if (string.IsNullOrEmpty(t) || t.Length > MaxTitle || !Printable(t) || t.Contains('\n')) return (null, "bad_title", $"title: 1 bis {MaxTitle} Zeichen, ohne Zeilenumbruch.");
        var b = body?.Trim() ?? "";
        if (b.Length > MaxBody || !Printable(b)) return (null, "bad_body", $"body: höchstens {MaxBody} Zeichen, reiner Text.");
        if (href is not null && HrefProblem(href) is { } hp) return (null, "bad_href", "href: " + hp);
        if ((person is null) == (role is null)) return (null, "bad_audience", "audience: genau eines von person und role.");
        Guid? p = null;
        if (person is not null)
        {
            if (!Guid.TryParse(person, out var g)) return (null, "bad_audience", "audience.person: die Kennung der Person bei JulOS (sub).");
            p = g;
        }
        if (role is not null && (role.Length is 0 or > MaxRole || !role.All(c => char.IsLetterOrDigit(c) || c is '-' or '_' or '.' or ':'))) return (null, "bad_audience", "audience.role: 1 bis 64 Zeichen (Buchstaben, Ziffern, - _ . :).");
        if (dedupe is { Length: > MaxDedupe } || dedupe is not null && !Printable(dedupe)) return (null, "bad_dedupe", $"dedupe: höchstens {MaxDedupe} Zeichen.");
        return (new NotifyMessage(t, b, href, p, role, string.IsNullOrEmpty(dedupe) ? null : dedupe), null, null);
    }

    /// <summary>Die Adresse muss relativ sein: ein Pfad ab "/", kein "//", kein Schema, keine Steuerzeichen oder Leerzeichen.</summary>
    public static string? HrefProblem(string href)
    {
        if (href.Length is 0 or > MaxHref) return $"1 bis {MaxHref} Zeichen.";
        if (href[0] != '/' || href.StartsWith("//", StringComparison.Ordinal) || href.StartsWith("/\\", StringComparison.Ordinal)) return "relativ, ein Pfad ab /.";
        if (href.Any(c => char.IsControl(c) || c is ' ' or '\\')) return "keine Leer- oder Steuerzeichen.";
        return null;
    }

    /// <summary>Die volle Adresse: der bei JulOS eingetragene Ursprung der App plus der Pfad (nichts wird aufgerufen, nichts verfolgt); null ohne Adresse.</summary>
    public static string? Join(string origin, string? href) => href is null ? null : origin.TrimEnd('/') + href;

    /// <summary>Der Name der App vor dem Titel, damit keine App als JulOS auftreten kann; der Titel bleibt bei 60 Zeichen des Aufrufers, der Name bei 40.</summary>
    public static string Title(string appName, string title)
    {
        var name = new string([.. appName.Where(c => !char.IsControl(c))]).Trim();
        if (name.Length > 40) name = name[..40];
        return name + ": " + title;
    }
}

/// <summary>
/// Merkt sich, welche Meldung (App, Zielgruppe, Kennung) in den letzten 30 Minuten schon zugestellt wurde. Gemerkt wird erst nach der Zustellung (<see cref="Record"/>): ein verworfener Aufruf (Grenze,
/// niemand erreicht) verbraucht die Kennung nicht. Hoechstens <see cref="MaxPerApp"/> Eintraege je App (der aelteste geht zuerst), abgelaufene werden bei jedem Aufruf entfernt. Nur im Speicher: ein
/// Neustart vergisst es, die Kennung ist eine Hilfe der App, kein Schutz.
/// </summary>
public sealed class NotifyDedupe(TimeProvider time)
{
    public const int MaxPerApp = 2000;
    private readonly Lock _gate = new();
    private readonly Dictionary<Guid, Dictionary<string, DateTimeOffset>> _apps = [];

    private Dictionary<string, DateTimeOffset> Live(Guid app, DateTimeOffset now)
    {
        if (!_apps.TryGetValue(app, out var map)) _apps[app] = map = [];
        foreach (var k in map.Where(e => now - e.Value >= NotifyRules.DedupeWindow).Select(e => e.Key).ToList()) map.Remove(k);
        return map;
    }

    /// <summary>true: dieselbe Kennung kam schon innerhalb des Fensters (nichts wird gemerkt).</summary>
    public bool Seen(Guid app, string audience, string dedupe)
    {
        lock (_gate) return Live(app, time.GetUtcNow()).ContainsKey(audience + "|" + dedupe);
    }

    /// <summary>Die Kennung gilt ab jetzt als zugestellt.</summary>
    public void Record(Guid app, string audience, string dedupe)
    {
        lock (_gate)
        {
            var now = time.GetUtcNow();
            var map = Live(app, now);
            map[audience + "|" + dedupe] = now;
            while (map.Count > MaxPerApp) map.Remove(map.MinBy(e => e.Value).Key);
        }
    }

    public int Count(Guid app) { lock (_gate) return Live(app, time.GetUtcNow()).Count; }
}

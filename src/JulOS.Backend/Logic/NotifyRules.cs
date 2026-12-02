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

/// <summary>Merkt sich, welche Meldung (App, Zielgruppe, Kennung) in den letzten 30 Minuten schon kam. Nur im Speicher: ein Neustart vergisst es, die Kennung ist eine Hilfe der App, kein Schutz.</summary>
public sealed class NotifyDedupe(TimeProvider time)
{
    private readonly ConcurrentDictionary<string, DateTimeOffset> _seen = new();

    /// <summary>true: neu, wird gemerkt; false: dieselbe Kennung kam schon innerhalb des Fensters.</summary>
    public bool Fresh(Guid app, string audience, string dedupe)
    {
        var now = time.GetUtcNow();
        if (_seen.Count > 5000) foreach (var (k, v) in _seen) if (now - v >= NotifyRules.DedupeWindow) _seen.TryRemove(k, out _);
        var key = app.ToString("N") + "|" + audience + "|" + dedupe;
        var fresh = true;
        _seen.AddOrUpdate(key, now, (_, old) => { if (now - old < NotifyRules.DedupeWindow) { fresh = false; return old; } return now; });
        return fresh;
    }
}

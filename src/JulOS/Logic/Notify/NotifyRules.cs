using System.Collections.Concurrent;
using Base.Web;

namespace JulOS.Notify;

/// <summary>Pure rules for the messages of apps (ported from the old <c>NotifyRules</c>, decision 65): the limits, the code a wrong message is refused with, the address and the title that cannot pass for JulOS's own.</summary>
public static class NotifyRules
{
    public const int PerAppPerHour = 20, PerPersonPerHour = 5, MaxRecipients = 50, MaxForeignRecipients = 500, MaxName = 40;
    public static readonly TimeSpan DedupeWindow = TimeSpan.FromMinutes(30), Hour = TimeSpan.FromHours(1);

    /// <summary>What is wrong with a message in the contract's words: the code the app reads and a text. The message's own check (<see cref="HubMessage.Problem"/>, the hub's limits that the app's outbox applies too) decides; the person must be the sub (a Guid).</summary>
    public static (string Code, string Text)? Problem(HubMessage m)
    {
        if (m.Problem() is not { } p) return m.Audience.Person is { } person && !Guid.TryParse(person, out _) ? ("bad_audience", "audience.person: the id of the person at JulOS (sub).") : null;
        var code = p.StartsWith("kind", StringComparison.Ordinal) ? "bad_kind" : p.StartsWith("title", StringComparison.Ordinal) ? "bad_title" : p.StartsWith("body", StringComparison.Ordinal) ? "bad_body"
            : p.StartsWith("href", StringComparison.Ordinal) ? "bad_href" : p.StartsWith("dedupe", StringComparison.Ordinal) ? "bad_dedupe" : "bad_audience";
        return (code, p);
    }

    /// <summary>The full address: the origin JulOS holds for the app plus the relative path (nothing is called, nothing followed); null without a path.</summary>
    public static string? Join(string origin, string? href) => href is null ? null : origin.TrimEnd('/') + href;

    /// <summary>The name of the app in front of the title, so no app can pass for JulOS; the name is cut at <see cref="MaxName"/>, control characters are dropped.</summary>
    public static string Title(string appName, string title) => Name(appName) + ": " + title.Trim();

    /// <summary>The app's name as it stands in a message: one line, cut to <see cref="MaxName"/>.</summary>
    public static string Name(string appName)
    {
        var name = new string([.. appName.Where(c => !char.IsControl(c))]).Trim();
        return name.Length > MaxName ? name[..MaxName] : name;
    }
}

/// <summary>
/// Remembers which message (app, audience, key) was delivered in the last 30 minutes (ported from the old <c>NotifyDedupe</c>). It is noted only AFTER delivery (<see cref="Record"/>): a refused call does not use the key up. At most <see cref="MaxPerApp"/> keys an app (the oldest
/// goes first), the expired ones go with every call. In memory: a restart forgets it, the key is a help of the app, no protection.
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

    /// <summary>True: the same key came inside the window (nothing is noted).</summary>
    public bool Seen(Guid app, string audience, string dedupe)
    {
        lock (_gate) return Live(app, time.GetUtcNow()).ContainsKey(audience + "|" + dedupe);
    }

    /// <summary>The key counts as delivered from now on.</summary>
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

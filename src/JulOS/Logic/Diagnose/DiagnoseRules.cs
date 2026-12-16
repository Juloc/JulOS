namespace JulOS.Diagnose;

/// <summary>
/// The rules of the diagnose page, pure (no clock, no data): how an error group is told (new, rare, fixed), how the lines add up to the head of the page, and the words of that head. A group is
/// <b>fixed</b> when it was not seen for <see cref="FixedAfter"/> (the app stopped reporting it; the daily sweep removes it after 30 days), <b>rare</b> when it was seen fewer than <see cref="RareBelow"/> times,
/// else <b>new</b> (it happens, and often). That is the one place of the rule; the owner reads "new" as "needs a look".
/// </summary>
public static class DiagnoseRules
{
    public static readonly TimeSpan FixedAfter = TimeSpan.FromDays(3);
    public const int RareBelow = 5, MaxGroups = 50;

    public static ErrorState StateOf(DateTimeOffset lastSeen, long count, DateTimeOffset now) =>
        now - lastSeen >= FixedAfter ? ErrorState.Fixed : count < RareBelow ? ErrorState.Rare : ErrorState.New;

    /// <summary>The health an error group counts as: new is broken, rare needs a look, fixed is information only.</summary>
    public static Health HealthOf(ErrorState s) => s switch { ErrorState.New => Health.Fail, ErrorState.Rare => Health.Warn, _ => Health.Info };

    /// <summary>The groups in the order of the page: new first, then rare, then fixed; the newest sighting first inside each.</summary>
    public static List<DiagErrorGroup> Order(IEnumerable<DiagErrorGroup> groups, DateTimeOffset now) =>
        [.. groups.OrderBy(g => (int)StateOf(g.Group.LastSeen, g.Group.Count, now)).ThenByDescending(g => g.Group.LastSeen)];

    /// <summary>The counts of the head: lines in order, lines that need a look, lines that are broken. Information lines are not counted.</summary>
    public readonly record struct Tally(int Ok, int Warn, int Fail)
    {
        public int Needs => Warn + Fail;

        /// <summary>The whole state: broken beats needs-a-look beats fine.</summary>
        public Health Overall => Fail > 0 ? Health.Fail : Warn > 0 ? Health.Warn : Health.Ok;
    }

    public static Tally Count(IEnumerable<Health> lines)
    {
        int ok = 0, warn = 0, fail = 0;
        foreach (var l in lines)
            switch (l) { case Health.Ok: ok++; break; case Health.Warn: warn++; break; case Health.Fail: fail++; break; }
        return new(ok, warn, fail);
    }

    /// <summary>A link is fine while its key lives; a revoked one is information, not a fault: the owner may have unlinked it on purpose (it can be connected again).</summary>
    public static Health Connection(DiagConnection c) => c.RevokedAt is null ? Health.Ok : Health.Info;

    /// <summary>The last backup: ok, failed, or never run (needs a look when the daily run is on, information when it is off).</summary>
    public static Health LastBackup(bool enabled, bool? ok) => ok switch { true => Health.Ok, false => Health.Fail, null => enabled ? Health.Warn : Health.Info };

    /// <summary>The restore test: ok, failed, or never run (information: it runs weekly after the first backup).</summary>
    public static Health Restore(bool? ok) => ok switch { true => Health.Ok, false => Health.Fail, null => Health.Info };

    /// <summary>The daily run: planned when on, needs a look when off.</summary>
    public static Health Schedule(bool enabled) => enabled ? Health.Ok : Health.Warn;

    /// <summary>Whether a running version is older than the catalog's (null when either is no version).</summary>
    public static bool? Outdated(string? running, string? catalog) =>
        JulOS.Links.BaseVersions.Compare(running, catalog) is { } c ? c < 0 : null;
}

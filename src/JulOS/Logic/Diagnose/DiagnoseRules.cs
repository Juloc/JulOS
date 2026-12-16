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

    /// <summary>
    /// How a link stands among all of them: a newer live link of the same app (the id the store knows it by, else the same address, else the same name) makes an older one a leftover (<see cref="LinkState.Replaced"/>), live or not;
    /// a taken-back link without such a successor is <see cref="LinkState.Cut"/>; a live one whose app did not answer is <see cref="LinkState.Silent"/>.
    /// </summary>
    public static LinkState StateOf(DiagConnection c, IReadOnlyList<DiagConnection> all, IReadOnlySet<string> silent)
    {
        var successor = all.Any(o => o.Id != c.Id && o.RevokedAt is null && SameApp(o, c) && (c.RevokedAt is not null || o.LinkedAt > c.LinkedAt));
        if (successor) return LinkState.Replaced;
        if (c.RevokedAt is not null) return LinkState.Cut;
        return silent.Contains(c.Origin) ? LinkState.Silent : LinkState.Live;
    }

    private static bool SameApp(DiagConnection a, DiagConnection b) =>
        a.StoreApp is not null && b.StoreApp is not null ? a.StoreApp == b.StoreApp
        : string.Equals(a.Origin, b.Origin, StringComparison.OrdinalIgnoreCase) || string.Equals(a.Name.Trim(), b.Name.Trim(), StringComparison.OrdinalIgnoreCase);

    /// <summary>A live link is fine; one whose app does not answer, or one taken back with nothing in its place, needs a look; a leftover replaced by a newer link is information only.</summary>
    public static Health Connection(LinkState s) => s switch { LinkState.Live => Health.Ok, LinkState.Replaced => Health.Info, _ => Health.Warn };

    /// <summary>Whether the owner may remove the row of a link here: every link but a live one that answers.</summary>
    public static bool Removable(LinkState s) => s != LinkState.Live;

    /// <summary>The links in the order of the page: live first, then those that need a look, the leftovers last; by name inside each.</summary>
    public static List<(DiagConnection Link, LinkState State)> Order(IReadOnlyList<DiagConnection> all, IReadOnlySet<string> silent) =>
        [.. all.Select(c => (c, StateOf(c, all, silent))).OrderBy(x => x.Item2).ThenBy(x => x.c.Name, StringComparer.OrdinalIgnoreCase)];

    /// <summary>The recovery key of the backup: confirmed is fine, anything else needs a look (without it a backup cannot be opened on a new server).</summary>
    public static Health RecoveryKey(bool open) => open ? Health.Warn : Health.Ok;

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

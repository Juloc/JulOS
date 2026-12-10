namespace JulOS.Backup;

/// <summary>
/// When the daily backup is due, as a small state the worker steps (pure: the clock and the settings are given). After a start with no fresh dump (the server was off at the time, a new installation) the first run is two minutes later; after a failure the next try is
/// in an hour, not the next day; after a success the next one is the set time of the next day. A change of the time setting moves a run that waits for its normal time, never a catch-up or a retry.
/// </summary>
public sealed class BackupSchedule(TimeZoneInfo zone)
{
    public static readonly TimeSpan CatchUp = TimeSpan.FromMinutes(2), Retry = TimeSpan.FromHours(1);

    private DateTimeOffset? _due;
    private TimeOnly _for;
    private bool _fixed;

    /// <summary>When the next run is due; null while nothing is planned (backup off, or not started yet).</summary>
    public DateTimeOffset? DueAt => _due;

    public void Begin(DateTimeOffset now, bool overdue, TimeOnly at)
    {
        _for = at;
        _fixed = overdue;
        _due = overdue ? now + CatchUp : BackupRules.NextRun(now, zone, at);
    }

    public bool Due(DateTimeOffset now, TimeOnly at)
    {
        if (_due is null) return false;
        if (!_fixed && _for != at) { _for = at; _due = BackupRules.NextRun(now, zone, at); }
        return now >= _due;
    }

    public void Succeeded(DateTimeOffset now, TimeOnly at)
    {
        _fixed = false;
        _for = at;
        _due = BackupRules.NextRun(now, zone, at);
    }

    public void Failed(DateTimeOffset now)
    {
        _fixed = true;
        _due = now + Retry;
    }

    /// <summary>Nothing is planned any more (the backup was switched off); <see cref="Begin"/> plans again.</summary>
    public void Reset() => _due = null;
}

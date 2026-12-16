using System.Text;
using JulOS.Backup;

namespace JulOS.Tests.Backup;

/// <summary>The pure rules of the backup (names, checksums, times, the schedule, paths) (step 9a). No database here. The recovery key is the base's; its old file is in `RecoveryKeyFormatTests`.</summary>
public class BackupRulesTests
{
    private static readonly DateTimeOffset T = new(2026, 12, 7, 2, 30, 0, TimeSpan.Zero);

    [Fact]
    public void A_dump_name_carries_its_utc_time_and_only_our_names_are_read_back()
    {
        var name = BackupRules.DumpName(new DateTimeOffset(2026, 12, 7, 3, 0, 5, TimeSpan.FromHours(1)));
        Assert.Equal("julos-db-20261207T020005Z.sql.gz.enc", name);          // the encrypted file; the OLD name (julos-db-...Z.sql.gz) is still read
        Assert.Equal(new DateTimeOffset(2026, 12, 7, 2, 0, 5, TimeSpan.Zero), BackupRules.ParseDumpTime(name));
        Assert.Equal(new DateTimeOffset(2026, 12, 7, 2, 0, 5, TimeSpan.Zero), BackupRules.ParseDumpTime("julos-db-20261207T020005Z.sql.gz"));          // an old file (decision 134)
        foreach (var other in new[] { "julos-db-.sql.gz", "julos-db-.sql.gz.enc", "julos-db-x.sql.gz.enc", "julos-db-20261207T020005Z.sql.enc", "julos-db-x.sql.gz", name + ".sha256", name + ".tmp", "notes.txt", "secret.key" }) Assert.Null(BackupRules.ParseDumpTime(other));
        Assert.True(BackupRules.IsOurTemporary(name + ".tmp"));
        Assert.True(BackupRules.IsOurTemporary(name + ".sha256.tmp"));
        Assert.True(BackupRules.IsOurTemporary("secret.key.tmp"));
        Assert.False(BackupRules.IsOurTemporary("holiday.tmp"));
    }

    [Fact]
    public void The_checksum_line_is_what_sha256sum_reads()
    {
        var hex = new string('a', 64);
        var line = BackupRules.HashLine(hex, "x.sql.gz");
        Assert.Equal(hex + "  x.sql.gz\n", Encoding.UTF8.GetString(line));
        Assert.Equal(hex, BackupRules.ParseHash(line));
        Assert.Equal(hex, BackupRules.ParseHash(Encoding.UTF8.GetBytes(hex.ToUpperInvariant() + " *x\r\n")));
        Assert.Equal("", BackupRules.ParseHash(Encoding.UTF8.GetBytes("short  x\n")));
        Assert.Equal("", BackupRules.ParseHash([]));
    }

    [Fact]
    public void The_next_run_is_the_set_time_of_today_or_tomorrow_on_the_clock_of_the_zone()
    {
        var utc = TimeZoneInfo.Utc;
        Assert.Equal(new DateTimeOffset(2026, 12, 7, 3, 0, 0, TimeSpan.Zero), BackupRules.NextRun(T, utc, new TimeOnly(3, 0)));
        Assert.Equal(new DateTimeOffset(2026, 12, 8, 3, 0, 0, TimeSpan.Zero), BackupRules.NextRun(T.AddHours(1), utc, new TimeOnly(3, 0)));
        var berlin = TimeZoneInfo.FindSystemTimeZoneById("Europe/Berlin");
        Assert.Equal(new DateTimeOffset(2026, 12, 8, 3, 0, 0, TimeSpan.FromHours(1)), BackupRules.NextRun(T, berlin, new TimeOnly(3, 0)));
        Assert.Equal(new TimeOnly(4, 5), BackupRules.ParseTime("04:05"));
        foreach (var bad in new[] { null, "", "4:05", "24:00", "04:60", "04-05", "04:5" }) Assert.Null(BackupRules.ParseTime(bad));
    }

    [Fact]
    public void The_schedule_catches_up_two_minutes_after_the_start_retries_after_an_hour_and_moves_with_the_time_setting()
    {
        var at = new TimeOnly(3, 0);
        var s = new BackupSchedule(TimeZoneInfo.Utc);
        Assert.False(s.Due(T, at));          // nothing planned yet
        s.Begin(T, overdue: true, at);
        Assert.False(s.Due(T.AddMinutes(1), at));
        Assert.True(s.Due(T.AddMinutes(2), at));
        s.Failed(T.AddMinutes(2));
        Assert.False(s.Due(T.AddMinutes(61), at));
        Assert.True(s.Due(T.AddMinutes(62), at));
        s.Succeeded(T.AddMinutes(62), at);
        Assert.Equal(new DateTimeOffset(2026, 12, 8, 3, 0, 0, TimeSpan.Zero), s.DueAt);

        // not overdue: the normal time, and a new time setting moves it (a catch-up or a retry is never moved)
        var n = new BackupSchedule(TimeZoneInfo.Utc);
        n.Begin(T, overdue: false, at);
        Assert.Equal(new DateTimeOffset(2026, 12, 7, 3, 0, 0, TimeSpan.Zero), n.DueAt);
        Assert.False(n.Due(T.AddMinutes(10), new TimeOnly(5, 0)));
        Assert.Equal(new DateTimeOffset(2026, 12, 7, 5, 0, 0, TimeSpan.Zero), n.DueAt);
        n.Reset();
        Assert.Null(n.DueAt);
    }

    [Fact]
    public void A_second_target_must_be_an_absolute_path_that_is_neither_the_backup_nor_the_data_folder()
    {
        const string backup = "/data/backup", data = "/data";
        Assert.Null(BackupRules.CopyPathProblem(null, backup, data));
        Assert.Null(BackupRules.CopyPathProblem("  ", backup, data));
        Assert.Null(BackupRules.CopyPathProblem("/mnt/second", backup, data));
        foreach (var bad in new[] { "relative", "/", "/mnt/../etc", "/mnt/x\ny", new string('a', 301) }) Assert.Equal("copy_path", BackupRules.CopyPathProblem(bad.StartsWith('a') ? "/" + bad : bad, backup, data));
        foreach (var same in new[] { "/data/backup", "/data/backup/", "/data/backup/sub" }) Assert.Equal("copy_same", BackupRules.CopyPathProblem(same, backup, data));
        foreach (var d in new[] { "/data", "/data/x", "/data/backups" }) Assert.Equal("copy_data", BackupRules.CopyPathProblem(d, backup, data));
    }

    [Fact]
    public void The_root_folder_is_refused_as_a_second_target_however_it_is_written()
    {
        // the root lies above the data folder (the dumps, the key and the plain copy would go into the root of the container); a way to write it that passes the shape check must not pass the guard (BIH-04)
        foreach (var root in new[] { "/.", "/./", "//", "///", "/./.", "/data/..x/.." }) Assert.NotNull(BackupRules.CopyPathProblem(root, "/data/backup", "/data"));
        foreach (var root in new[] { "/.", "/./", "//", "/./." }) Assert.Equal("copy_data", BackupRules.CopyPathProblem(root, "/data/backup", "/data"));
        // a folder next to the data folder is still fine, and the data folder is not taken for a root
        Assert.Null(BackupRules.CopyPathProblem("/mnt/second/", "/data/backup", "/data"));
        Assert.Null(BackupRules.CopyPathProblem("/mnt/.", "/data/backup", "/data"));
    }

    [Fact]
    public void The_settings_rules_take_a_good_value_and_refuse_every_other()
    {
        Assert.NotNull(BackupSettings.Normalize("backup.time", "\"04:30\""));
        Assert.Null(BackupSettings.Normalize("backup.time", "\"4:30\""));
        Assert.Null(BackupSettings.Normalize("backup.time", "4"));
        Assert.NotNull(BackupSettings.Normalize("backup.keepDays", "14"));
        Assert.Null(BackupSettings.Normalize("backup.keepDays", "0"));
        Assert.Null(BackupSettings.Normalize("backup.keepDays", "91"));
        Assert.NotNull(BackupSettings.Normalize("backup.copyPath", "\"\""));
        Assert.NotNull(BackupSettings.Normalize("backup.copyPath", "\"/mnt/second/\""));
        Assert.Null(BackupSettings.Normalize("backup.copyPath", "\"mnt/second\""));
        Assert.Null(BackupSettings.Normalize("backup.copyPath", "\"/a/../b\""));
        Assert.Null(BackupSettings.Normalize("backup.enabled", "\"yes\""));
        // a stored value that is wrong reads as its default (nothing stops the app)
        var cfg = BackupSettings.Parse([("backup.keepDays", "500"), ("backup.time", "\"zz\""), ("backup.enabled", "false"), ("backup.keyCopy", "true")]);
        Assert.Equal(BackupConfig.Default with { Enabled = false, KeyCopy = true }, cfg);
        Assert.False(BackupConfig.Default.KeyCopy);          // WEAK: off unless the owner says so
    }

    /// <summary>The retention rule of JulOS before decision 134, kept here as the reference: the newest dump never goes, a dump older than the limit goes.</summary>
    private static string[] OldRule(IEnumerable<(string Name, DateTimeOffset When)> dumps, DateTimeOffset now, int keepDays)
    {
        var limit = now.AddDays(-keepDays);
        return [.. dumps.OrderByDescending(d => d.When).Skip(1).Where(d => d.When < limit).Select(d => d.Name).Order(StringComparer.Ordinal)];
    }

    [Fact]
    public void The_base_retention_with_the_policy_of_JulOS_takes_away_exactly_what_the_old_rule_took_away()
    {
        var random = new Random(134);
        var now = new DateTimeOffset(2026, 12, 16, 3, 0, 0, TimeSpan.Zero);
        for (var round = 0; round < 400; round++)
        {
            var keepDays = random.Next(1, 91);
            var count = random.Next(1, 12);
            // several on one day (a "Back up now"), some on the limit itself, some far behind; none after now
            var dumps = Enumerable.Range(0, count).Select(i => (Name: BackupRules.DumpName(now.AddMinutes(-random.Next(0, 24 * 60 * 200))), When: default(DateTimeOffset))).Select(d => (d.Name, When: BackupRules.ParseDumpTime(d.Name)!.Value)).DistinctBy(d => d.Name).ToList();
            if (round % 5 == 0) dumps.Add((BackupRules.DumpName(now.AddDays(-keepDays)), now.AddDays(-keepDays)));          // exactly on the limit: it stays
            dumps = [.. dumps.DistinctBy(d => d.Name)];
            Assert.Equal(OldRule(dumps, now, keepDays), BackupRules.DumpsToDelete(dumps, now, keepDays));
        }
        // the named cases
        var one = new[] { (BackupRules.DumpName(now.AddDays(-200)), now.AddDays(-200)) };
        Assert.Empty(BackupRules.DumpsToDelete(one, now, 1));          // the only dump stays however old
        var day = new[] { (Name: "julos-db-20261215T010000Z.sql.gz.enc", When: now.AddDays(-1).AddHours(-2)), (Name: "julos-db-20261215T020000Z.sql.gz.enc", When: now.AddDays(-1).AddHours(-1)), (Name: "julos-db-20261216T020000Z.sql.gz.enc", When: now.AddHours(-1)) };
        Assert.Empty(BackupRules.DumpsToDelete(day, now, 14));          // two on one day: both stay, as before
        Assert.Equal(new[] { "julos-db-20261215T010000Z.sql.gz.enc", "julos-db-20261215T020000Z.sql.gz.enc" }, BackupRules.DumpsToDelete(day, now, 1));
    }
}

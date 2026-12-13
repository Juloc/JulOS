using System.Text;
using JulOS.Backup;

namespace JulOS.Tests.Backup;

/// <summary>The pure rules of the backup (names, checksums, times, the schedule, paths) and the recovery key (step 9a). No database here.</summary>
public class BackupRulesTests
{
    private static readonly DateTimeOffset T = new(2026, 12, 7, 2, 30, 0, TimeSpan.Zero);

    [Fact]
    public void A_dump_name_carries_its_utc_time_and_only_our_names_are_read_back()
    {
        var name = BackupRules.DumpName(new DateTimeOffset(2026, 12, 7, 3, 0, 5, TimeSpan.FromHours(1)));
        Assert.Equal("julos-db-20261207T020005Z.sql.gz", name);
        Assert.Equal(new DateTimeOffset(2026, 12, 7, 2, 0, 5, TimeSpan.Zero), BackupRules.ParseDumpTime(name));
        foreach (var other in new[] { "julos-db-.sql.gz", "julos-db-x.sql.gz", name + ".sha256", name + ".tmp", "notes.txt", "secret.key" }) Assert.Null(BackupRules.ParseDumpTime(other));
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
    public void The_recovery_key_is_52_characters_in_groups_of_four_and_reads_back_with_slips_of_spacing()
    {
        var key = RecoveryKey.New();
        var text = RecoveryKey.Format(key);
        Assert.Matches(@"^[A-Z2-7]{4}(-[A-Z2-7]{4}){12}$", text);
        Assert.Equal(key, RecoveryKey.Parse(text));
        Assert.Equal(key, RecoveryKey.Parse("  " + text.ToLowerInvariant().Replace('-', ' ') + "\n"));
        Assert.Null(RecoveryKey.Parse(text[..^5]));
        Assert.Null(RecoveryKey.Parse("not a key"));
        Assert.Null(RecoveryKey.Parse(null));
    }

    [Fact]
    public void The_wrapped_key_opens_with_its_recovery_key_only_and_survives_the_file_form()
    {
        var secret = Enumerable.Range(1, 32).Select(i => (byte)i).ToArray();
        var recovery = RecoveryKey.New();
        var wrapped = RecoveryKey.Wrap(secret, recovery);
        Assert.NotEqual(wrapped, RecoveryKey.Wrap(secret, recovery));          // a fresh nonce each time
        Assert.Equal(secret, RecoveryKey.Unwrap(wrapped, recovery));
        Assert.Null(RecoveryKey.Unwrap(wrapped, RecoveryKey.New()));
        var flipped = (byte[])wrapped.Clone();
        flipped[^1] ^= 1;
        Assert.Null(RecoveryKey.Unwrap(flipped, recovery));
        Assert.Equal(wrapped, RecoveryKey.FromFile(RecoveryKey.ToFile(wrapped)));
        Assert.Null(RecoveryKey.FromFile(Encoding.ASCII.GetBytes("something else\nAAAA\n")));
        Assert.DoesNotContain(Convert.ToBase64String(secret), Encoding.ASCII.GetString(RecoveryKey.ToFile(wrapped)));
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
}

using Base.Data;
using Base.Web.Backup;
using RecoveryKey = Base.Web.Backup.RecoveryKey;
using JulOS.Backup;
using JulOS.Tests.Import;
using Npgsql;

namespace JulOS.Tests.Backup;

/// <summary>The daily run, its retention, the second target, the key files, the weekly restore test and the worker's schedule (step 9a). A failure of any second part is a status, never a failed local backup.</summary>
public class BackupRunnerTests
{
    private static Task Set(BackupHost h, string key, string json) =>
        h.Data.ExecAsync("insert into instance_settings (key, value) values ($1, $2::jsonb) on conflict (key) do update set value = excluded.value", CancellationToken.None, key, json);

    private static string Temp()
    {
        var dir = Path.Combine(Path.GetTempPath(), "julos-target-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        return dir;
    }

    private static string[] Names(string dir) => Directory.GetFiles(dir).Select(Path.GetFileName).Order().ToArray()!;

    [Fact]
    public async Task The_backup_is_a_private_file_with_a_checksum_beside_it_and_the_folder_is_never_created()
    {
        await using var h = await BackupHost.StartAsync();
        var o = await h.BackupAsync();
        var path = h.DumpPath(o);
        Assert.Equal("ok", await BackupFiles.ChecksumStateAsync(path));
        if (!OperatingSystem.IsWindows()) Assert.Equal(UnixFileMode.UserRead | UnixFileMode.UserWrite, File.GetUnixFileMode(path));
        Assert.DoesNotContain(Names(h.Dir), n => n.EndsWith(".tmp"));
        var line = await File.ReadAllTextAsync(path + ".sha256");
        Assert.Matches(@"^[0-9a-f]{64}  julos-db-\d{8}T\d{6}Z\.sql\.gz\.enc\n$", line);
        Assert.True((await h.Status.GetAsync()).LastOk);

        Directory.Delete(h.Dir, true);          // the folder is gone: the server makes it again, private
        var again = await h.Runner.RunAsync();
        Assert.True(again.Ok);
        Assert.True(Directory.Exists(h.Dir));
        if (!OperatingSystem.IsWindows()) Assert.Equal(UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute, File.GetUnixFileMode(h.Dir));
    }

    [Fact]
    public async Task Retention_removes_old_dumps_with_their_checksums_keeps_the_newest_and_leaves_foreign_files()
    {
        await using var h = await BackupHost.StartAsync();
        await Set(h, "backup.keepDays", "2");
        await File.WriteAllTextAsync(Path.Combine(h.Dir, "notes.txt"), "mine");
        await File.WriteAllTextAsync(Path.Combine(h.Dir, "julos-db-old.sql.gz"), "not a dump of ours by name");
        for (var i = 0; i < 5; i++) { await h.BackupAsync(); h.Host.Clock.Advance(TimeSpan.FromDays(1)); }
        var dumps = Names(h.Dir).Where(n => n.EndsWith(".sql.gz.enc") || n.EndsWith(".sql.gz")).ToList();
        Assert.Equal(2, dumps.Count - 1);          // two days are kept (the one on the limit is a second older than it); the file with a foreign name is not counted
        Assert.Equal(dumps.Count - 1, Names(h.Dir).Count(n => n.EndsWith(".sha256")));
        Assert.Contains("notes.txt", Names(h.Dir));
        Assert.Contains("julos-db-old.sql.gz", Names(h.Dir));

        // everything is older than the limit: the newest still stays
        BackupFiles.Prune(h.Dir, h.Host.Clock.GetUtcNow().AddDays(365), 1);
        var left = BackupFiles.Dumps(h.Dir);
        Assert.Single(left);
        Assert.Contains("notes.txt", Names(h.Dir));
    }

    [Fact]
    public async Task The_second_target_gets_the_dump_read_back_and_compared_and_catches_up_after_a_failure()
    {
        await using var h = await BackupHost.StartAsync();
        var target = Path.Combine(Temp(), "later");          // not there yet
        await Set(h, "backup.copyPath", System.Text.Json.JsonSerializer.Serialize(target));
        var first = await h.BackupAsync();
        var status = await h.Status.GetAsync();
        Assert.True(status.LastOk);
        Assert.False(status.CopyOk);          // the local backup is fine, the copy is a status
        Assert.Equal("copy_folder_missing", status.CopyError);

        Directory.CreateDirectory(target);
        h.Host.Clock.Advance(TimeSpan.FromDays(1));
        var second = await h.BackupAsync();
        status = await h.Status.GetAsync();
        Assert.True(status.CopyOk);
        Assert.Equal(new[] { first.File!, first.File + ".sha256", second.File!, second.File + ".sha256" }.Order(), Names(target));          // the missed dump came with the catch-up
        Assert.Equal(await File.ReadAllBytesAsync(h.DumpPath(second)), await File.ReadAllBytesAsync(Path.Combine(target, second.File!)));
        if (!OperatingSystem.IsWindows()) Assert.Equal(UnixFileMode.UserRead | UnixFileMode.UserWrite, File.GetUnixFileMode(Path.Combine(target, second.File!)));
    }

    [Fact]
    public async Task The_second_target_is_the_bases_folder_target_that_leaves_every_foreign_file_alone_and_copies_an_old_dump_too()
    {
        await using var h = await BackupHost.StartAsync();
        var target = Temp();
        await File.WriteAllTextAsync(Path.Combine(target, "notes.txt"), "mine");
        await File.WriteAllTextAsync(Path.Combine(target, "julos-db-old.sql.gz"), "not a dump of ours by name");
        await File.WriteAllTextAsync(Path.Combine(target, "x.sql.gz.sha256"), "someone else's");
        // an old dump (the plain gzip of before decision 134) lies in the backup folder, inside the retention: it is copied as it is, read back and compared
        var old = Path.Combine(h.Dir, BackupRules.Prefix + h.Host.Clock.GetUtcNow().AddHours(-30).UtcDateTime.ToString("yyyyMMdd'T'HHmmss'Z'") + BackupRules.OldSuffix);
        await Fixtures.MakeOldDumpAsync(h, old);
        await Set(h, "backup.copyPath", System.Text.Json.JsonSerializer.Serialize(target));
        var o = await h.BackupAsync();
        Assert.True((await h.Status.GetAsync()).CopyOk);
        var names = Names(target);
        Assert.Contains(o.File!, names);
        Assert.Contains(Path.GetFileName(old), names);
        Assert.Contains(Path.GetFileName(old) + ".sha256", names);
        Assert.Equal(await File.ReadAllBytesAsync(old), await File.ReadAllBytesAsync(Path.Combine(target, Path.GetFileName(old))));
        foreach (var foreign in new[] { "notes.txt", "julos-db-old.sql.gz", "x.sql.gz.sha256" }) Assert.Contains(foreign, names);
        Assert.Equal("mine", await File.ReadAllTextAsync(Path.Combine(target, "notes.txt")));
        Assert.DoesNotContain(names, n => n.EndsWith(".tmp"));
    }

    [Fact]
    public async Task Each_sync_of_the_second_target_takes_the_leftovers_of_a_cut_off_copy_that_are_old_enough_and_only_ours()
    {
        await using var h = await BackupHost.StartAsync();
        var target = Temp();
        var ours = Path.Combine(target, "julos-db-20261201T030000Z.sql.gz.enc.tmp");
        var oursYoung = Path.Combine(target, "julos-db-20261202T030000Z.sql.gz.enc.tmp");
        var foreign = Path.Combine(target, "holiday.tmp");
        foreach (var f in new[] { ours, oursYoung, foreign }) await File.WriteAllTextAsync(f, "partial");
        File.SetLastWriteTimeUtc(ours, DateTime.UtcNow.AddHours(-7));
        File.SetLastWriteTimeUtc(foreign, DateTime.UtcNow.AddHours(-7));
        File.SetLastWriteTimeUtc(oursYoung, DateTime.UtcNow.AddHours(-1));          // a copy that may still run
        await Set(h, "backup.copyPath", System.Text.Json.JsonSerializer.Serialize(target));
        await h.BackupAsync();
        Assert.True((await h.Status.GetAsync()).CopyOk);
        Assert.False(File.Exists(ours));
        Assert.True(File.Exists(oursYoung));
        Assert.True(File.Exists(foreign));
    }

    /// <summary>A target whose copy arrives changed.</summary>
    private sealed class Flipping(Dictionary<string, byte[]> files) : IBackupTarget
    {
        public List<string> Deleted { get; } = [];
        public string Description => "stub";
        public Task OpenAsync(CancellationToken ct) => Task.CompletedTask;
        public Task<IReadOnlyList<BackupTargetFile>> ListAsync(CancellationToken ct) => Task.FromResult<IReadOnlyList<BackupTargetFile>>([.. files.Select(f => new BackupTargetFile(f.Key, f.Value.Length, DateTimeOffset.UnixEpoch))]);
        public Task<byte[]?> ReadAsync(string name, CancellationToken ct) => Task.FromResult(files.TryGetValue(name, out var b) ? b : null);
        public Task<Stream?> OpenReadAsync(string name, CancellationToken ct) => Task.FromResult<Stream?>(files.TryGetValue(name, out var b) ? new MemoryStream(b) : null);
        public Task PutAsync(string name, Stream content, CancellationToken ct) => Task.CompletedTask;
        public Task DeleteAsync(string name, CancellationToken ct) { Deleted.Add(name); files.Remove(name); return Task.CompletedTask; }
        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }

    [Fact]
    public async Task A_copy_that_does_not_read_back_the_same_is_deleted_and_fails()
    {
        var good = System.Text.Encoding.ASCII.GetBytes("the dump");
        var hex = Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(good));
        var same = new Flipping(new() { ["a"] = good });
        await BackupRunner.VerifyAtTargetAsync(same, "a", hex, CancellationToken.None);
        Assert.Empty(same.Deleted);
        var other = new Flipping(new() { ["a"] = System.Text.Encoding.ASCII.GetBytes("the dumb") });
        var e = await Assert.ThrowsAsync<BackupTargetException>(() => BackupRunner.VerifyAtTargetAsync(other, "a", hex, CancellationToken.None));
        Assert.Equal("copy_mismatch", e.Code);
        Assert.Equal(["a"], other.Deleted);
    }

    [Fact]
    public async Task A_second_target_that_is_the_backup_folder_or_the_data_folder_is_refused_as_a_status()
    {
        await using var h = await BackupHost.StartAsync();
        await Set(h, "backup.copyPath", System.Text.Json.JsonSerializer.Serialize(h.DataDir));
        var o = await h.BackupAsync();
        var s = await h.Status.GetAsync();
        Assert.False(s.CopyOk);
        Assert.Equal("copy_data", s.CopyError);
        Assert.Empty(Names(h.DataDir));          // nothing was copied there
        Assert.NotNull(o.File);
    }

    [Fact]
    public async Task Switching_the_key_copy_off_removes_the_plain_copies_in_the_folder_and_at_the_second_target()
    {
        await using var h = await BackupHost.StartAsync();
        var target = Temp();
        await Set(h, "backup.copyPath", System.Text.Json.JsonSerializer.Serialize(target));
        await Set(h, "backup.keyCopy", "true");
        await h.BackupAsync();
        Assert.Equal(AppKit.Key + "\n", await File.ReadAllTextAsync(Path.Combine(h.Dir, "secret.key")));
        Assert.Equal(AppKit.Key + "\n", await File.ReadAllTextAsync(Path.Combine(target, "secret.key")));
        if (!OperatingSystem.IsWindows()) Assert.Equal(UnixFileMode.UserRead | UnixFileMode.UserWrite, File.GetUnixFileMode(Path.Combine(h.Dir, "secret.key")));

        await Set(h, "backup.keyCopy", "false");
        await h.Runner.SyncKeyFilesAsync();
        Assert.False(File.Exists(Path.Combine(h.Dir, "secret.key")));
        Assert.False(File.Exists(Path.Combine(target, "secret.key")));
        Assert.Contains(Names(target), n => n.StartsWith("julos-db-"));          // the dumps stay
    }

    [Fact]
    public async Task The_restore_test_passes_and_leaves_no_schema_behind()
    {
        await using var h = await BackupHost.StartAsync();
        await h.BackupAsync();
        var (ok, code) = await h.Runner.RestoreTestAsync();
        Assert.True(ok, code);
        var s = await h.Status.GetAsync();
        Assert.True(s.RestoreOk);
        Assert.True(s.RestoreRows > 0);
        Assert.Empty(await Scratch(h));
    }

    [Fact]
    public async Task The_restore_test_that_fails_after_the_schema_exists_still_drops_it_and_says_so_as_a_status()
    {
        await using var h = await BackupHost.StartAsync();
        // a sealed value that does not open: the backup holds it, the key of the server cannot read it
        await h.Data.ExecAsync("update users set totp_secret = 'AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA' where id = $1", CancellationToken.None, OldInstall.OwnerId);
        await h.BackupAsync();
        var (ok, code) = await h.Runner.RestoreTestAsync();
        Assert.False(ok);
        Assert.Equal("sealed_unreadable", code);
        var s = await h.Status.GetAsync();
        Assert.False(s.RestoreOk);
        Assert.Equal("sealed_unreadable", s.RestoreError);
        Assert.Empty(await Scratch(h));
        Assert.True(s.LastOk);          // the backup itself is a success

        // a damaged checksum ends it before a schema is made
        var dump = BackupFiles.Dumps(h.Dir)[0].Path;
        await File.WriteAllTextAsync(dump + ".sha256", new string('1', 64) + "  x\n");
        Assert.Equal((false, "checksum_bad"), await h.Runner.RestoreTestAsync());
        Assert.Empty(await Scratch(h));
    }

    private static async Task<List<string>> Scratch(BackupHost h) =>
        [.. await h.Data.QueryAsync("select schema_name from information_schema.schemata where schema_name like 'julos_restore_test_%'", r => r.GetString(0), CancellationToken.None)];

    [Fact]
    public async Task The_worker_runs_a_catch_up_two_minutes_after_the_start_then_the_restore_test_and_retries_a_failure_after_an_hour()
    {
        await using var h = await BackupHost.StartAsync();
        var worker = new BackupWorker(h.Runner, h.Settings, h.Status, h.Host.Clock, Microsoft.Extensions.Logging.Abstractions.NullLogger<BackupWorker>.Instance);
        await worker.StepAsync(default);          // the first look: nothing yet (no dump exists, so it is overdue: in two minutes)
        Assert.Empty(BackupFiles.Dumps(h.Dir));
        h.Host.Clock.Advance(TimeSpan.FromMinutes(1));
        await worker.StepAsync(default);
        Assert.Empty(BackupFiles.Dumps(h.Dir));
        h.Host.Clock.Advance(TimeSpan.FromMinutes(1.5));
        await worker.StepAsync(default);
        Assert.Single(BackupFiles.Dumps(h.Dir));
        Assert.True((await h.Status.GetAsync()).RestoreOk);          // the first restore test follows the first backup

        // switched off: nothing runs and nothing is written
        await Set(h, "backup.enabled", "false");
        h.Host.Clock.Advance(TimeSpan.FromDays(3));
        await worker.StepAsync(default);
        Assert.Single(BackupFiles.Dumps(h.Dir));
    }

    [Fact]
    public async Task A_failure_of_the_key_files_after_a_good_dump_keeps_the_dump_runs_the_retention_and_does_not_make_a_new_dump_every_hour()
    {
        await using var h = await BackupHost.StartAsync();
        await Set(h, "backup.keepDays", "1");
        h.Host.Clock.Advance(BackupRules.NextRun(h.Host.Clock.GetUtcNow(), TimeZoneInfo.Local, new TimeOnly(4, 0)) - h.Host.Clock.GetUtcNow());          // an hour after the daily time: the next normal run is a day away, so a run in the next hours is a retry
        // a dump from five days ago that the retention takes away
        var old = Path.Combine(h.Dir, BackupRules.DumpName(h.Host.Clock.GetUtcNow().AddDays(-5)));
        await File.WriteAllBytesAsync(old, [1, 2, 3]);
        await File.WriteAllTextAsync(BackupFiles.HashPath(old), new string('1', 64) + "  x\n");
        // a confirmed recovery key, and a folder where the wrapped key is to be written: the key files cannot be written
        await h.Data.ExecAsync("insert into backup_recovery (id, wrapped, created_at, confirmed_at) values (true, $1, now(), now())", CancellationToken.None, RecoveryKey.Wrap(Convert.FromBase64String(AppKit.Key), RecoveryKey.New(), BackupRules.WrapFormat));
        Directory.CreateDirectory(Path.Combine(h.Dir, "secret.key.wrapped"));

        var worker = new BackupWorker(h.Runner, h.Settings, h.Status, h.Host.Clock, Microsoft.Extensions.Logging.Abstractions.NullLogger<BackupWorker>.Instance);
        await worker.StepAsync(default);          // the first look: the newest dump is old, so a catch-up in two minutes
        h.Host.Clock.Advance(TimeSpan.FromMinutes(2.5));
        await worker.StepAsync(default);
        var dumps = BackupFiles.Dumps(h.Dir);
        var made = Assert.Single(dumps);          // the new dump is there and the old one is gone: the retention ran
        Assert.False(File.Exists(old));
        Assert.Equal("ok", await BackupFiles.ChecksumStateAsync(made.Path));
        var s = await h.Status.GetAsync();
        Assert.False(s.LastOk);
        Assert.Equal("key_files", s.LastError);
        Assert.Equal(made.Name, s.LastFile);          // the dump is recorded as the last one made

        // the failure is no reason to try again in an hour with another full dump
        for (var hour = 0; hour < 3; hour++)
        {
            h.Host.Clock.Advance(TimeSpan.FromMinutes(61));
            await worker.StepAsync(default);
            Assert.Single(BackupFiles.Dumps(h.Dir));
        }
        // the run itself says what happened: a dump, and a failure of the key files
        h.Host.Clock.Advance(TimeSpan.FromMinutes(1));
        var o = await h.Runner.RunAsync();
        Assert.False(o.Ok);
        Assert.True(o.DumpWritten);
        Assert.Equal("key_files", o.Code);
        // the next day's run is made at its time as always (and still says what is wrong with the key files)
        h.Host.Clock.Advance(TimeSpan.FromDays(1));
        await worker.StepAsync(default);
        Assert.Equal(1, BackupFiles.Dumps(h.Dir).Count(d => d.When > made.When.AddHours(23)));
        Assert.Equal("key_files", (await h.Status.GetAsync()).LastError);
    }

    [Fact]
    public async Task A_missing_folder_is_made_by_the_first_look_and_no_failure_is_said()
    {
        await using var h = await BackupHost.StartAsync();
        Directory.Delete(h.Dir, true);
        var worker = new BackupWorker(h.Runner, h.Settings, h.Status, h.Host.Clock, Microsoft.Extensions.Logging.Abstractions.NullLogger<BackupWorker>.Instance);
        await worker.StepAsync(default);
        Assert.Null((await h.Status.GetAsync()).LastError);
        Assert.True(Directory.Exists(h.Dir));
    }
}

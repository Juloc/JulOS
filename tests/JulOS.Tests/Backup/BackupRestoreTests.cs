using System.IO.Compression;
using System.Text;
using Base.Accounts;
using Base.Data;
using Base.Web;
using BackupException = Base.Web.Backup.BackupException;
using RecoveryKey = Base.Web.Backup.RecoveryKey;
using JulOS.Backup;
using JulOS.Tests.Import;
using Npgsql;

namespace JulOS.Tests.Backup;

/// <summary>The dump and the safe restore (step 9a, docs/BACKUP.md): all or nothing, the key and the database stay as they were until everything opens (the owner's requirement).</summary>
public class BackupRestoreTests
{
    private static readonly StringWriter Quiet = new();

    private static string Env(string connection, string dataDir, string name) => name switch { "BASE_DB" => connection, "BASE_DATA" => dataDir, _ => null! };

    private static async Task<(int Code, string Out, string Err)> RestoreAsync(string connection, string dataDir, params string[] args)
    {
        var o = new StringWriter(); var e = new StringWriter();
        var code = await BackupCommand.RunAsync(["restore", .. args], n => Env(connection, dataDir, n), o, e, readSecret: () => throw new InvalidOperationException("no prompt expected"));
        return (code, o.ToString(), e.ToString());
    }

    private static string NewDataDir(string? key)
    {
        var dir = Path.Combine(Path.GetTempPath(), "julos-data-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        if (key is not null) File.WriteAllText(Path.Combine(dir, "secret.key"), key + "\n");
        return dir;
    }

    /// <summary>The files beside the key that a restore leaves: the new key, the copy of the old one.</summary>
    private static string[] KeyLeftovers(string dir) => Directory.GetFiles(dir).Select(Path.GetFileName).Where(n => n!.StartsWith("secret.key.", StringComparison.Ordinal)).ToArray()!;

    private static string OtherKey => Convert.ToBase64String(Enumerable.Repeat((byte)9, 32).ToArray());

    /// <summary>Makes the recovery key of the host and confirms it, as the page does; gives the text to type.</summary>
    private static async Task<string> ConfirmedRecoveryAsync(BackupHost h)
    {
        var key = RecoveryKey.New();
        await h.Data.ExecAsync("insert into backup_recovery (id, wrapped, created_at, confirmed_at) values (true, $1, now(), now()) on conflict (id) do update set wrapped = excluded.wrapped, created_at = now(), confirmed_at = now()", CancellationToken.None, RecoveryKey.Wrap(Convert.FromBase64String(AppKit.Key), key, BackupRules.WrapFormat));
        return RecoveryKey.Format(key);
    }

    [Fact]
    public async Task A_dump_restores_into_a_fresh_database_and_every_sealed_value_opens_with_the_key()
    {
        await using var h = await BackupHost.StartAsync();
        var outcome = await h.BackupAsync();
        var (conn, data, _) = await h.NewDatabaseAsync();
        await using var _d = data;
        var dataDir = NewDataDir(AppKit.Key);
        var r = await RestoreAsync(conn, dataDir, h.DumpPath(outcome));
        Assert.True(r.Code == 0, r.Err + r.Out);
        Assert.Contains("restore: ok", r.Out);
        Assert.Equal(await BackupHost.CountAsync(h.Data, "users"), await BackupHost.CountAsync(data, "users"));
        Assert.Equal(1, await BackupHost.CountAsync(data, "vault_entries"));
        await using var c = await data.OpenConnectionAsync();
        var report = await SealedColumns.CheckAsync(c, null, BackupHost.Box, CancellationToken.None);
        Assert.True(report.Ok);
        Assert.True(report.Total >= 3);          // an authenticator secret per person, the signing key, the vault value
        // the authenticator secret of the owner opens with the key and gives the same text on both sides
        var owner = OldInstall.OwnerId;
        await using var q = data.CreateCommand("select totp_secret from users where id = $1");
        q.Parameters.AddWithValue(owner);
        Assert.Equal(OldInstall.OwnerSecret, BackupHost.Box.Decrypt(Convert.FromBase64String((string)(await q.ExecuteScalarAsync())!), owner));
    }

    [Fact]
    public async Task A_cut_off_or_flipped_dump_changes_nothing()
    {
        await using var h = await BackupHost.StartAsync();
        var outcome = await h.BackupAsync();
        var bytes = await File.ReadAllBytesAsync(h.DumpPath(outcome));
        var (conn, data, _) = await h.NewDatabaseAsync();
        await using var _d = data;
        var dataDir = NewDataDir(AppKit.Key);

        // no .sha256 beside the copies: only the end marker of the dump itself tells it is whole
        var work = Path.Combine(Path.GetTempPath(), "julos-cut-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(work);
        var cut = Path.Combine(work, "cut.sql.gz");
        await File.WriteAllBytesAsync(cut, bytes[..(bytes.Length / 2)]);
        var r = await RestoreAsync(conn, dataDir, cut);
        Assert.NotEqual(0, r.Code);
        Assert.False(await BackupHost.HasTableAsync(data, "users"));          // the whole restore was taken back, the migrations with it

        var flipped = Path.Combine(work, "flipped.sql.gz");
        var copy = (byte[])bytes.Clone();
        copy[copy.Length / 2] ^= 0xFF;
        await File.WriteAllBytesAsync(flipped, copy);
        r = await RestoreAsync(conn, dataDir, flipped);
        Assert.NotEqual(0, r.Code);
        Assert.False(await BackupHost.HasTableAsync(data, "users"));
        Directory.Delete(work, true);
    }

    [Fact]
    public async Task A_dump_with_a_shortened_body_but_a_whole_gzip_is_refused_for_its_missing_end()
    {
        await using var h = await BackupHost.StartAsync();
        var outcome = await h.BackupAsync();
        string text;
        using (var opened = await DumpFile.OpenAsync(h.DumpPath(outcome), Convert.FromBase64String(AppKit.Key), h.Dir)) text = await opened.Reader.ReadToEndAsync();          // the encrypted file, opened with the key; the shortened copy below is the OLD format
        var work = Path.Combine(Path.GetTempPath(), "julos-end-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(work);
        var path = Path.Combine(work, "short.sql.gz");
        await using (var gz = new GZipStream(File.Create(path), CompressionLevel.Fastest)) await gz.WriteAsync(Encoding.UTF8.GetBytes(text[..(text.Length - 40)]));
        var (conn, data, _) = await h.NewDatabaseAsync();
        await using var _d = data;
        var r = await RestoreAsync(conn, NewDataDir(AppKit.Key), path);
        Assert.NotEqual(0, r.Code);
        Assert.False(await BackupHost.HasTableAsync(data, "users"));
        Directory.Delete(work, true);
    }

    [Fact]
    public async Task A_checksum_that_does_not_match_is_refused_before_anything_is_read()
    {
        await using var h = await BackupHost.StartAsync();
        var outcome = await h.BackupAsync();
        var path = h.DumpPath(outcome);
        await File.WriteAllTextAsync(path + ".sha256", new string('0', 64) + "  " + Path.GetFileName(path) + "\n");
        var (conn, data, _) = await h.NewDatabaseAsync();
        await using var _d = data;
        var r = await RestoreAsync(conn, NewDataDir(AppKit.Key), path);
        Assert.Equal(1, r.Code);
        Assert.Contains("checksum", r.Err);
        Assert.False(await BackupHost.HasTableAsync(data, "users"));          // not even the migrations ran
    }

    [Fact]
    public async Task A_wrong_recovery_key_changes_nothing_neither_the_database_nor_the_key_file()
    {
        await using var h = await BackupHost.StartAsync();
        await ConfirmedRecoveryAsync(h);
        await h.BackupAsync();
        var outcome = (await h.Runner.RunAsync());
        var (conn, data, _) = await h.NewDatabaseAsync();
        await using var _d = data;
        var dataDir = NewDataDir(OtherKey);
        var wrong = Path.Combine(dataDir, "wrong.txt");
        await File.WriteAllTextAsync(wrong, RecoveryKey.Format(RecoveryKey.New()));
        var r = await RestoreAsync(conn, dataDir, h.DumpPath(outcome), "--recovery-key-file", wrong);
        Assert.Equal(1, r.Code);
        Assert.False(await BackupHost.HasTableAsync(data, "users"));
        Assert.Equal(OtherKey + "\n", await File.ReadAllTextAsync(Path.Combine(dataDir, "secret.key")));
        Assert.Empty(KeyLeftovers(dataDir));
    }

    [Fact]
    public async Task The_right_recovery_key_restores_and_keeps_the_old_key_as_a_before_restore_file()
    {
        await using var h = await BackupHost.StartAsync();
        var recovery = await ConfirmedRecoveryAsync(h);
        await h.Runner.SyncKeyFilesAsync();
        var outcome = await h.BackupAsync();
        Assert.True(File.Exists(Path.Combine(h.Dir, "secret.key.wrapped")));
        var (conn, data, _) = await h.NewDatabaseAsync();
        await using var _d = data;
        var dataDir = NewDataDir(OtherKey);          // a new server with a key of its own that does not fit the dump
        var file = Path.Combine(dataDir, "rk.txt");
        await File.WriteAllTextAsync(file, recovery);
        var r = await RestoreAsync(conn, dataDir, h.DumpPath(outcome), "--recovery-key-file", file);
        Assert.True(r.Code == 0, r.Err + r.Out);
        Assert.Equal(AppKit.Key + "\n", await File.ReadAllTextAsync(Path.Combine(dataDir, "secret.key")));
        var kept = Assert.Single(Directory.GetFiles(dataDir, "secret.key.before-restore-*"));
        Assert.Equal(OtherKey + "\n", await File.ReadAllTextAsync(kept));
        Assert.False(File.Exists(Path.Combine(dataDir, "secret.key.new")));
        Assert.Equal(await BackupHost.CountAsync(h.Data, "users"), await BackupHost.CountAsync(data, "users"));
    }

    [Fact]
    public async Task A_forced_restore_with_a_key_that_does_not_fit_keeps_the_old_database_and_the_old_key_file()
    {
        await using var h = await BackupHost.StartAsync();
        var outcome = await h.BackupAsync();
        var (conn, data, _) = await h.NewDatabaseAsync();
        await using var _d = data;
        // a database that is in use already: the same dump, restored with the right key first
        var good = NewDataDir(AppKit.Key);
        Assert.Equal(0, (await RestoreAsync(conn, good, h.DumpPath(outcome))).Code);
        await data.ExecAsync("update users set name = 'changed-after' where id = $1", CancellationToken.None, OldInstall.OwnerId);
        // without --force a database with rows is not replaced
        Assert.Equal(1, (await RestoreAsync(conn, good, h.DumpPath(outcome))).Code);
        // with --force but a key that does not belong to the dump: everything is taken back, exit 3
        var dataDir = NewDataDir(OtherKey);
        var keyFile = Path.Combine(dataDir, "dump.key");
        await File.WriteAllTextAsync(keyFile, OtherKey);
        var r = await RestoreAsync(conn, dataDir, h.DumpPath(outcome), "--key", keyFile, "--force");
        Assert.Equal(3, r.Code);
        await using var q = data.CreateCommand("select name from users where id = $1");
        q.Parameters.AddWithValue(OldInstall.OwnerId);
        Assert.Equal("changed-after", (string)(await q.ExecuteScalarAsync())!);
        Assert.Equal(OtherKey + "\n", await File.ReadAllTextAsync(Path.Combine(dataDir, "secret.key")));
        Assert.Empty(KeyLeftovers(dataDir));
    }

    [Fact]
    public async Task A_restore_whose_key_cannot_be_put_in_place_after_the_commit_has_its_own_exit_code_and_the_other_codes_keep_their_meaning()
    {
        await using var h = await BackupHost.StartAsync();
        var outcome = await h.BackupAsync();
        var (conn, data, _) = await h.NewDatabaseAsync();
        await using var _d = data;
        // no key file in the data folder (a new server) and a FOLDER where secret.key is to go: the restore commits, then the key cannot be renamed into place
        var dataDir = NewDataDir(null);
        Directory.CreateDirectory(Path.Combine(dataDir, "secret.key"));
        var keyFile = Path.Combine(NewDataDir(null), "dump.key");
        await File.WriteAllTextAsync(keyFile, AppKit.Key);
        var r = await RestoreAsync(conn, dataDir, h.DumpPath(outcome), "--key", keyFile);
        Assert.Equal(BackupCommand.ExitKeyNotInPlace, r.Code);
        Assert.Equal(4, BackupCommand.ExitKeyNotInPlace);
        Assert.NotEqual(BackupCommand.ExitKeyDoesNotFit, r.Code);
        Assert.Contains("ATTENTION", r.Err);
        Assert.Equal(await BackupHost.CountAsync(h.Data, "users"), await BackupHost.CountAsync(data, "users"));          // the database IS restored
        Assert.Equal(AppKit.Key + "\n", await File.ReadAllTextAsync(Path.Combine(dataDir, "secret.key.new")));          // the key waits where the text says

        // the other codes: 3 only where everything was taken back, 2 a wrong call, 1 refused
        var wrongKey = Path.Combine(NewDataDir(null), "other.key");
        await File.WriteAllTextAsync(wrongKey, OtherKey);
        var (conn2, data2, _) = await h.NewDatabaseAsync();
        await using var _d2 = data2;
        var back = await RestoreAsync(conn2, NewDataDir(null), h.DumpPath(outcome), "--key", wrongKey);
        Assert.Equal(BackupCommand.ExitKeyDoesNotFit, back.Code);
        Assert.False(await BackupHost.HasTableAsync(data2, "users"));
        Assert.Equal(2, (await RestoreAsync(conn2, NewDataDir(null))).Code);
        Assert.Equal(1, (await RestoreAsync(conn2, NewDataDir(null), Path.Combine(dataDir, "missing.sql.gz"))).Code);
    }

    [Fact]
    public async Task A_restore_of_the_same_installation_uses_its_own_key_and_replaces_with_force()
    {
        await using var h = await BackupHost.StartAsync();
        var outcome = await h.BackupAsync();
        var (conn, data, _) = await h.NewDatabaseAsync();
        await using var _d = data;
        var dataDir = NewDataDir(AppKit.Key);
        Assert.Equal(0, (await RestoreAsync(conn, dataDir, h.DumpPath(outcome))).Code);
        await data.ExecAsync("update users set name = 'changed-after' where id = $1", CancellationToken.None, OldInstall.OwnerId);
        var r = await RestoreAsync(conn, dataDir, h.DumpPath(outcome), "--force");
        Assert.True(r.Code == 0, r.Err);
        await using var q = data.CreateCommand("select name from users where id = $1");
        q.Parameters.AddWithValue(OldInstall.OwnerId);
        Assert.NotEqual("changed-after", (string)(await q.ExecuteScalarAsync())!);
        Assert.Empty(KeyLeftovers(dataDir));          // the key did not change
    }

    // ---- a dump of an older version: the schema as the dump had it, the rows, then the newer scripts (BIH-01, base decision 606) ----

    private static readonly Guid DesktopHost = Guid.NewGuid();
    private static readonly Guid HostHost = Guid.NewGuid();

    /// <summary>The JulOS scripts up to 010 (the state before the data steps of 011 and 012), the base's sets whole.</summary>
    private static IReadOnlyList<MigrationSet> SetsUpTo010 =>
        [AccountsModule.Migrations, BaseApp.Migrations, new MigrationSet("julos", [.. JulOSHost.Migrations.Scripts.Where(m => string.CompareOrdinal(m.Id, "julos/010_backup") <= 0)])];

    /// <summary>Writes a dump of a database that was migrated only up to 010 and holds two agents and a request to join: what a dump of that version looks like.</summary>
    private static async Task<string> OlderDumpAsync(BackupHost h)
    {
        var (_, src, _) = await h.NewDatabaseAsync();
        await using var _s = src;
        await new Migrator(src, SetsUpTo010).RunAsync();
        var user = Guid.NewGuid(); var app = Guid.NewGuid();
        await src.ExecAsync("insert into users (id, name, password_hash, totp_secret) values ($1, 'older-person', 'x', 'x')", CancellationToken.None, user);
        await src.ExecAsync("insert into oidc_apps (id, name, client_id, secret_hash, redirect_uris, roles) values ($1, 'Old app', 'old-app', 'x', $2, $3)", CancellationToken.None, app, new[] { "https://old.example.com/cb" }, new[] { "user" });
        await src.ExecAsync("insert into app_requests (user_id, app_id) values ($1, $2)", CancellationToken.None, user, app);
        foreach (var (host, platform) in new[] { (HostHost, "linux-host"), (DesktopHost, "linux") })
        {
            await src.ExecAsync("insert into hosts (id, user_id, name) values ($1, $2, $3)", CancellationToken.None, host, user, platform);
            await src.ExecAsync("insert into agents (host_id, user_id, token_hash, platform) values ($1, $2, $3, $4)", CancellationToken.None, host, user, "hash-" + platform, platform);
        }
        var text = new StringWriter();
        await DbDump.WriteAsync(src, text, DateTimeOffset.UtcNow);
        var dump = text.ToString();
        Assert.Contains("-- migrations ", dump);
        Assert.DoesNotContain("julos/011_agent_roles", dump);          // it really is the older shape
        return dump;
    }

    private static async Task<string> ScalarAsync(NpgsqlDataSource data, string sql, params object[] args)
    {
        await using var q = data.Cmd(sql, args);
        return Convert.ToString(await q.ExecuteScalarAsync())!;
    }

    [Fact]
    public async Task A_dump_of_an_older_version_restores_and_the_data_steps_of_the_newer_scripts_run_on_its_rows()
    {
        await using var h = await BackupHost.StartAsync();
        var dump = await OlderDumpAsync(h);
        var (_, target, _) = await h.NewDatabaseAsync();
        await using var _t = target;
        var summary = await DbDump.RestoreAsync(target, new StringReader(dump), replace: false, JulOSHost.AllMigrations);
        // 011: every agent that existed is legacy, the role follows the platform; 012: the request that existed is not announced again
        Assert.Equal("2", await ScalarAsync(target, "select count(*) from agents where legacy"));
        Assert.Equal("host", await ScalarAsync(target, "select role from agents where host_id = $1", HostHost));
        Assert.Equal("desktop", await ScalarAsync(target, "select role from agents where host_id = $1", DesktopHost));
        Assert.Equal("True", await ScalarAsync(target, "select notified from app_requests"));
        Assert.Equal(JulOSHost.AllMigrations.SelectMany(s => s.Scripts).Count().ToString(), await ScalarAsync(target, "select count(*) from schema_migrations"));
        Assert.False(await BackupHost.HasTableAsync(target, "tool_apps"));          // 013 dropped it after the copy
        Assert.DoesNotContain("tool_apps", summary.Rows.Keys);
        Assert.Equal(2, summary.Rows["agents"]);
    }

    [Fact]
    public async Task A_target_that_was_started_at_the_newest_state_is_rebuilt_to_the_dump_and_migrated_again_with_force()
    {
        await using var h = await BackupHost.StartAsync();
        var dump = await OlderDumpAsync(h);
        var (_, target, _) = await h.NewDatabaseAsync();
        await using var _t = target;
        await new Migrator(target, JulOSHost.AllMigrations).RunAsync();          // a server that started on an empty database
        await DbDump.RestoreAsync(target, new StringReader(dump), replace: false, JulOSHost.AllMigrations);          // empty: no force needed
        Assert.Equal("True", await ScalarAsync(target, "select notified from app_requests"));
        await target.ExecAsync("insert into users (id, name, password_hash, totp_secret) values ($1, 'later-person', 'x', 'x')", CancellationToken.None, Guid.NewGuid());
        var refused = await Assert.ThrowsAsync<BackupException>(() => DbDump.RestoreAsync(target, new StringReader(dump), replace: false, JulOSHost.AllMigrations));
        Assert.Equal("not_empty", refused.Code);
        await DbDump.RestoreAsync(target, new StringReader(dump), replace: true, JulOSHost.AllMigrations);
        Assert.Equal("1", await ScalarAsync(target, "select count(*) from users where name = 'older-person'"));
        Assert.Equal("0", await ScalarAsync(target, "select count(*) from users where name = 'later-person'"));
        Assert.Equal("2", await ScalarAsync(target, "select count(*) from agents where legacy"));
    }

    [Fact]
    public async Task A_dump_that_names_an_unknown_migration_is_refused_as_newer_and_the_target_stays_as_it_was()
    {
        await using var h = await BackupHost.StartAsync();
        var dump = (await OlderDumpAsync(h)).Replace("-- migrations ", "-- migrations julos/099_from_the_future,");
        var (_, empty, _) = await h.NewDatabaseAsync();
        await using var _e = empty;
        var e = await Assert.ThrowsAsync<BackupException>(() => DbDump.RestoreAsync(empty, new StringReader(dump), replace: false, JulOSHost.AllMigrations));
        Assert.Equal("newer_version", e.Code);
        Assert.False(await BackupHost.HasTableAsync(empty, "users"));
        var (_, used, _) = await h.NewDatabaseAsync();
        await using var _u = used;
        await new Migrator(used, JulOSHost.AllMigrations).RunAsync();
        await used.ExecAsync("insert into users (id, name, password_hash, totp_secret) values ($1, 'keeper', 'x', 'x')", CancellationToken.None, Guid.NewGuid());
        e = await Assert.ThrowsAsync<BackupException>(() => DbDump.RestoreAsync(used, new StringReader(dump), replace: true, JulOSHost.AllMigrations));
        Assert.Equal("newer_version", e.Code);
        Assert.Equal("1", await ScalarAsync(used, "select count(*) from users where name = 'keeper'"));
    }

    [Fact]
    public async Task A_restore_that_fails_in_the_middle_leaves_the_target_with_its_schema_and_rows_as_they_were()
    {
        await using var h = await BackupHost.StartAsync();
        var dump = await OlderDumpAsync(h);
        var (_, target, _) = await h.NewDatabaseAsync();
        await using var _t = target;
        await new Migrator(target, JulOSHost.AllMigrations).RunAsync();
        await target.ExecAsync("insert into users (id, name, password_hash, totp_secret) values ($1, 'keeper', 'x', 'x')", CancellationToken.None, Guid.NewGuid());
        var before = await ScalarAsync(target, "select string_agg(id, ',' order by id) from schema_migrations");

        async Task AssertUntouchedAsync()
        {
            Assert.Equal("1", await ScalarAsync(target, "select count(*) from users where name = 'keeper'"));
            Assert.Equal("0", await ScalarAsync(target, "select count(*) from users where name = 'older-person'"));
            Assert.Equal(before, await ScalarAsync(target, "select string_agg(id, ',' order by id) from schema_migrations"));
            Assert.False(await BackupHost.HasTableAsync(target, "tool_apps"));          // the schema is the newest one again, not the dump's
        }

        // cut off after some rows were copied
        var cut = dump[..dump.LastIndexOf("-- end", StringComparison.Ordinal)];
        var e = await Assert.ThrowsAsync<BackupException>(() => DbDump.RestoreAsync(target, new StringReader(cut), replace: true, JulOSHost.AllMigrations));
        Assert.Equal("cut_off", e.Code);
        await AssertUntouchedAsync();
        // everything read and the newer scripts run, then the last check says no
        await Assert.ThrowsAsync<InvalidOperationException>(() => DbDump.RestoreAsync(target, new StringReader(dump), replace: true, JulOSHost.AllMigrations,
            beforeCommit: (_, _, _) => throw new InvalidOperationException("a sealed value does not open")));
        await AssertUntouchedAsync();
    }

    [Fact]
    public async Task The_create_command_writes_a_dump_that_the_checksum_file_confirms()
    {
        await using var h = await BackupHost.StartAsync();
        var o = new StringWriter(); var e = new StringWriter();
        var code = await BackupCommand.RunAsync(["create"], n => Env(h.Host.Kit.Connection, h.DataDir, n) ?? (n == "BASE_SECRET_KEY" ? AppKit.Key : null!), o, e, paths: h.Paths);
        Assert.True(code == 0, e.ToString());
        var dump = Assert.Single(Directory.GetFiles(h.Dir, "julos-db-*.sql.gz.enc"));
        Assert.True(File.Exists(dump + ".sha256"));
        Assert.Equal("ok", await BackupFiles.ChecksumStateAsync(dump));
    }
}

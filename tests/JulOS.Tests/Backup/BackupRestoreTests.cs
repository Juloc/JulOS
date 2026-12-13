using System.IO.Compression;
using System.Text;
using Base.Accounts;
using Base.Data;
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
        await h.Data.ExecAsync("insert into backup_recovery (id, wrapped, created_at, confirmed_at) values (true, $1, now(), now()) on conflict (id) do update set wrapped = excluded.wrapped, created_at = now(), confirmed_at = now()", CancellationToken.None, RecoveryKey.Wrap(Convert.FromBase64String(AppKit.Key), key));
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
        Assert.Equal(0, await BackupHost.CountAsync(data, "users"));          // the schema may exist (the migrations ran), but no row

        var flipped = Path.Combine(work, "flipped.sql.gz");
        var copy = (byte[])bytes.Clone();
        copy[copy.Length / 2] ^= 0xFF;
        await File.WriteAllBytesAsync(flipped, copy);
        r = await RestoreAsync(conn, dataDir, flipped);
        Assert.NotEqual(0, r.Code);
        Assert.Equal(0, await BackupHost.CountAsync(data, "users"));
        Directory.Delete(work, true);
    }

    [Fact]
    public async Task A_dump_with_a_shortened_body_but_a_whole_gzip_is_refused_for_its_missing_end()
    {
        await using var h = await BackupHost.StartAsync();
        var outcome = await h.BackupAsync();
        var text = await new StreamReader(new GZipStream(File.OpenRead(h.DumpPath(outcome)), CompressionMode.Decompress)).ReadToEndAsync();
        var work = Path.Combine(Path.GetTempPath(), "julos-end-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(work);
        var path = Path.Combine(work, "short.sql.gz");
        await using (var gz = new GZipStream(File.Create(path), CompressionLevel.Fastest)) await gz.WriteAsync(Encoding.UTF8.GetBytes(text[..(text.Length - 40)]));
        var (conn, data, _) = await h.NewDatabaseAsync();
        await using var _d = data;
        var r = await RestoreAsync(conn, NewDataDir(AppKit.Key), path);
        Assert.NotEqual(0, r.Code);
        Assert.Equal(0, await BackupHost.CountAsync(data, "users"));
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
        Assert.Equal(0, await BackupHost.CountAsync(data2, "users"));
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

    [Fact]
    public async Task The_create_command_writes_a_dump_that_the_checksum_file_confirms()
    {
        await using var h = await BackupHost.StartAsync();
        var o = new StringWriter(); var e = new StringWriter();
        var code = await BackupCommand.RunAsync(["create"], n => Env(h.Host.Kit.Connection, h.DataDir, n) ?? (n == "BASE_SECRET_KEY" ? AppKit.Key : null!), o, e, paths: h.Paths);
        Assert.True(code == 0, e.ToString());
        var dump = Assert.Single(Directory.GetFiles(h.Dir, "julos-db-*.sql.gz"));
        Assert.True(File.Exists(dump + ".sha256"));
        Assert.Equal("ok", await BackupFiles.ChecksumStateAsync(dump));
    }
}

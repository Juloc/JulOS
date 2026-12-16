using System.IO.Compression;
using System.Text;
using Base.Web.Backup;
using JulOS.Backup;
using JulOS.Tests.Import;
using BackupException = Base.Web.Backup.BackupException;

namespace JulOS.Tests.Backup;

/// <summary>
/// The file of a dump (decision 134): new files are the base's RFC 8188 format and only that; an OLD file (the gzip of before, made by the old code: a fixture) is read by its header and restores like a new one. The old format is never written.
/// </summary>
public class DumpFileTests
{
    private static byte[] Key => Convert.FromBase64String(AppKit.Key);

    private static string Env(string connection, string dataDir, string name) => name switch { "BASE_DB" => connection, "BASE_DATA" => dataDir, _ => null! };

    private static async Task<(int Code, string Out, string Err)> RestoreAsync(string connection, string dataDir, params string[] args)
    {
        var o = new StringWriter(); var e = new StringWriter();
        var code = await BackupCommand.RunAsync(["restore", .. args], n => Env(connection, dataDir, n), o, e, readSecret: () => throw new InvalidOperationException("no prompt expected"));
        return (code, o.ToString(), e.ToString());
    }

    private static string NewFolder()
    {
        var dir = Path.Combine(Path.GetTempPath(), "julos-dump-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        return dir;
    }

    [Fact]
    public void The_header_tells_the_format_not_the_name()
    {
        var header = new byte[21];
        System.Security.Cryptography.RandomNumberGenerator.Fill(header.AsSpan(0, 16));
        new byte[] { 0, 1, 0, 0, 0 }.CopyTo(header, 16);
        Assert.Equal(DumpFile.Form.Encrypted, DumpFile.Sniff(header));
        header[0] = 0x1f; header[1] = 0x8b;          // a salt may begin like a gzip file: the rest of the header decides
        Assert.Equal(DumpFile.Form.Encrypted, DumpFile.Sniff(header));
        Assert.Equal(DumpFile.Form.Gzip, DumpFile.Sniff([0x1f, 0x8b, 8, 0, 0, 0, 0, 0, 0, 3, 1, 2, 3, 4, 5, 6, 7, 8, 9, 10, 11]));
        Assert.Equal(DumpFile.Form.Text, DumpFile.Sniff(Encoding.UTF8.GetBytes("-- JulOS backup format 2\n")));
        Assert.Equal(DumpFile.Form.Text, DumpFile.Sniff([]));
    }

    [Fact]
    public async Task A_new_backup_is_an_RFC_8188_file_of_the_base_with_the_gzip_of_the_dump_inside_and_no_plain_copy_beside_it()
    {
        await using var h = await BackupHost.StartAsync();
        var o = await h.BackupAsync();
        var path = h.DumpPath(o);
        Assert.EndsWith(".sql.gz.enc", path);
        var bytes = await File.ReadAllBytesAsync(path);
        // the header of RFC 8188: salt (16), the record size 65536 as four bytes, an empty key id
        Assert.Equal(new byte[] { 0, 1, 0, 0, 0 }, bytes[16..21]);
        Assert.Equal(DumpFile.Form.Encrypted, DumpFile.Sniff(path));
        Assert.DoesNotContain("COPY ", Encoding.Latin1.GetString(bytes));
        // the base's own reader opens it with the secret key: inside is a gzip, and in it the text of the dump
        using var plain = new MemoryStream();
        await EncryptedStream.DecryptAsync(new MemoryStream(bytes), plain, Key, CancellationToken.None);
        Assert.Equal(DumpFile.Form.Gzip, DumpFile.Sniff(plain.ToArray()));
        plain.Position = 0;
        Assert.StartsWith(DbDump.Magic, await new StreamReader(new GZipStream(plain, CompressionMode.Decompress)).ReadToEndAsync());
        // another key opens nothing
        var wrong = Assert.ThrowsAsync<BackupException>(() => EncryptedStream.DecryptAsync(new MemoryStream(bytes), new MemoryStream(), Enumerable.Repeat((byte)9, 32).ToArray(), CancellationToken.None));
        Assert.Equal(BackupException.Corrupt, (await wrong).Code);
        // the old format is never written again: no plain gzip dump, no plain copy of a restore, in the folder
        Assert.DoesNotContain(Directory.GetFiles(h.Dir), f => f.EndsWith(".sql.gz") || Path.GetFileName(f).StartsWith(BackupRules.RestoreTempPrefix));
        // two runs of the same data are two files with their own salt
        var second = await h.BackupAsync();
        Assert.NotEqual(bytes[..16], (await File.ReadAllBytesAsync(h.DumpPath(second)))[..16]);
    }

    [Fact]
    public async Task A_new_file_restores_with_the_key_of_the_server_and_leaves_no_plain_copy()
    {
        await using var h = await BackupHost.StartAsync();
        var o = await h.BackupAsync();
        var (conn, data, _) = await h.NewDatabaseAsync();
        await using var _d = data;
        var dataDir = NewFolder();
        await File.WriteAllTextAsync(Path.Combine(dataDir, "secret.key"), AppKit.Key + "\n");
        var r = await RestoreAsync(conn, dataDir, h.DumpPath(o));
        Assert.True(r.Code == 0, r.Err + r.Out);
        Assert.Equal(await BackupHost.CountAsync(h.Data, "users"), await BackupHost.CountAsync(data, "users"));
        Assert.Empty(Directory.GetFiles(Path.Combine(dataDir, "backup"), BackupRules.RestoreTempPrefix + "*"));
    }

    [Fact]
    public async Task A_new_file_with_a_wrong_key_is_stopped_before_anything_is_changed_with_the_exit_code_of_a_key_that_does_not_fit()
    {
        await using var h = await BackupHost.StartAsync();
        var o = await h.BackupAsync();
        var (conn, data, _) = await h.NewDatabaseAsync();
        await using var _d = data;
        var dataDir = NewFolder();
        await File.WriteAllTextAsync(Path.Combine(dataDir, "secret.key"), Convert.ToBase64String(Enumerable.Repeat((byte)9, 32).ToArray()) + "\n");
        var r = await RestoreAsync(conn, dataDir, h.DumpPath(o));
        Assert.Equal(BackupCommand.ExitKeyDoesNotFit, r.Code);
        Assert.Contains("does not open with the key", r.Err);
        Assert.False(await BackupHost.HasTableAsync(data, "users"));
        Assert.Empty(Directory.GetFiles(Path.Combine(dataDir, "backup"), BackupRules.RestoreTempPrefix + "*"));
    }

    [Fact]
    public async Task An_old_backup_made_by_the_old_code_restores_with_its_made_up_key()
    {
        await using var h = await BackupHost.StartAsync();
        var dataDir = NewFolder();
        var oldDump = Path.Combine(dataDir, "old.sql.gz");
        await Fixtures.MakeOldDumpAsync(h, oldDump);
        Assert.Equal(DumpFile.Form.Gzip, DumpFile.Sniff(oldDump));          // it is the old format: a plain gzip
        var (conn, data, _) = await h.NewDatabaseAsync();
        await using var _d = data;
        var r = await RestoreAsync(conn, dataDir, oldDump, "--key", Fixtures.WriteSecretKeyFile(dataDir));
        Assert.True(r.Code == 0, r.Err + r.Out);
        Assert.Contains("restore: ok", r.Out);
        Assert.True(await BackupHost.CountAsync(data, "users") > 0);
        Assert.Equal(Fixtures.SecretKey + "\n", await File.ReadAllTextAsync(Path.Combine(dataDir, "secret.key")));
        Assert.Empty(Directory.GetFiles(Path.Combine(dataDir, "backup"), BackupRules.RestoreTempPrefix + "*"));
    }

    [Fact]
    public async Task An_old_backup_restores_with_the_old_wrapped_key_and_the_old_recovery_key_on_a_new_server()
    {
        await using var h = await BackupHost.StartAsync();
        var folder = NewFolder();
        var dump = Path.Combine(folder, "julos-db-20261201T030000Z.sql.gz");
        await Fixtures.MakeOldDumpAsync(h, dump);
        File.Copy(Fixtures.Path(Fixtures.OldWrapped), Path.Combine(folder, "secret.key.wrapped"));
        var (conn, data, _) = await h.NewDatabaseAsync();
        await using var _d = data;
        var dataDir = NewFolder();          // a new server: no key of its own
        var r = await RestoreAsync(conn, dataDir, dump, "--recovery-key-file", Fixtures.Path(Fixtures.OldRecoveryKey));
        Assert.True(r.Code == 0, r.Err + r.Out);
        Assert.Equal(Fixtures.SecretKey + "\n", await File.ReadAllTextAsync(Path.Combine(dataDir, "secret.key")));
    }

    [Fact]
    public async Task An_old_backup_with_a_key_that_does_not_fit_is_taken_back_by_the_check_of_the_sealed_values()
    {
        await using var h = await BackupHost.StartAsync();
        var (conn, data, _) = await h.NewDatabaseAsync();
        await using var _d = data;
        var dataDir = NewFolder();
        var wrongKey = Path.Combine(dataDir, "wrong.key");
        await File.WriteAllTextAsync(wrongKey, Convert.ToBase64String(Enumerable.Repeat((byte)9, 32).ToArray()));
        var oldDump = Path.Combine(dataDir, "old.sql.gz");
        await Fixtures.MakeOldDumpAsync(h, oldDump);
        var r = await RestoreAsync(conn, dataDir, oldDump, "--key", wrongKey);
        Assert.Equal(BackupCommand.ExitKeyDoesNotFit, r.Code);
        Assert.Contains("sealed values", r.Err);
        Assert.False(await BackupHost.HasTableAsync(data, "users"));
    }

    [Fact]
    public async Task The_weekly_restore_test_reads_an_old_file_and_a_new_one_and_the_old_ones_stay_in_the_list_of_dumps()
    {
        await using var h = await BackupHost.StartAsync();
        // an old file, newer than anything else in the folder: the old file is made from this host, so it is sealed with the key of the test host
        var old = Path.Combine(h.Dir, BackupRules.Prefix + h.Host.Clock.GetUtcNow().AddHours(1).UtcDateTime.ToString("yyyyMMdd'T'HHmmss'Z'") + BackupRules.OldSuffix);
        await Fixtures.MakeOldDumpAsync(h, old);
        await BackupFiles.EnsureHashFileAsync(old);
        Assert.Equal(old, BackupFiles.Dumps(h.Dir).First().Path);
        var (ok, code) = await h.Runner.RestoreTestAsync();
        Assert.True(ok, code);
        File.Delete(old);
        File.Delete(BackupFiles.HashPath(old));
        await h.BackupAsync();
        (ok, code) = await h.Runner.RestoreTestAsync();
        Assert.True(ok, code);
        Assert.Empty(Directory.GetFiles(h.Dir, BackupRules.RestoreTempPrefix + "*"));
    }

    [Fact]
    public async Task A_new_file_that_is_cut_off_or_changed_is_refused_with_a_code_of_its_own()
    {
        await using var h = await BackupHost.StartAsync();
        var o = await h.BackupAsync();
        var bytes = await File.ReadAllBytesAsync(h.DumpPath(o));
        var work = NewFolder();
        var cut = Path.Combine(work, "cut.sql.gz.enc");
        await File.WriteAllBytesAsync(cut, bytes[..(bytes.Length - 40)]);
        var e = await Assert.ThrowsAsync<BackupException>(() => DumpFile.OpenAsync(cut, Key, work));
        Assert.Contains(e.Code, new[] { "cut_off", "file_key" });          // the end record is gone or its tag does not check
        var flipped = Path.Combine(work, "flipped.sql.gz.enc");
        var copy = (byte[])bytes.Clone();
        copy[^5] ^= 0xFF;
        await File.WriteAllBytesAsync(flipped, copy);
        e = await Assert.ThrowsAsync<BackupException>(() => DumpFile.OpenAsync(flipped, Key, work));
        Assert.Equal("file_key", e.Code);
        Assert.Empty(Directory.GetFiles(work, BackupRules.RestoreTempPrefix + "*"));
    }
}

using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using Base.Accounts;
using Base.Data;
using Base.Web.Backup;
using Microsoft.Extensions.Logging;
using Npgsql;

namespace JulOS.Backup;

/// <summary>
/// The backup runs (docs/BACKUP.md): a dump of the database and its checksum into the folder (<c>backup</c> in the data folder), the key files beside it, the retention, the copy to the second target, and the weekly test that reads the newest dump back into a throw-away schema.
/// One run at a time (a click of the owner and the daily run wait for each other). A failure is a status with a code, never an exception that stops the server; a failure of the second target or of the test never makes the local backup a failure, and a failure of the key files (after a good dump) is a status of its own that leaves the dump, the retention and the copy as they are.
/// Ported from the old JulOS's <c>BackupService</c> (folder target only). No cryptography of its own: the dump file is the base's <see cref="EncryptedStream"/> (<see cref="DumpFile"/>), the key files use the base's <see cref="RecoveryKey"/>, the second target is the base's <see cref="FolderTarget"/> (decision 134).
/// </summary>
public sealed class BackupRunner(NpgsqlDataSource db, BackupPaths paths, BackupKey key, BackupSettings settings, BackupStatusStore status, RecoveryStore recovery, BackupDatabase database, TimeProvider clock, ILogger<BackupRunner> log)
{
    public static readonly TimeSpan TestEvery = TimeSpan.FromDays(7);

    private readonly SemaphoreSlim _gate = new(1, 1), _copyGate = new(1, 1);

    public BackupPaths Paths => paths;

    // ---- the daily backup ----

    /// <summary>One backup now. Gives the outcome; the status table says the same. The folder is made when it is missing and must be writable.</summary>
    public async Task<BackupOutcome> RunAsync(CancellationToken ct = default)
    {
        await _gate.WaitAsync(ct);
        try
        {
            var cfg = await settings.ReadAsync(ct);
            try { BackupFiles.EnsureFolder(paths.Dir); } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { /* FolderProblem says it */ }
            if (BackupFiles.FolderProblem(paths.Dir) is { } problem) return await FailAsync(problem, paths.Dir, ct);
            var now = clock.GetUtcNow();
            var final = Path.Combine(paths.Dir, BackupRules.DumpName(now));
            var tmp = final + ".tmp";
            DumpSummary summary;
            string hex;
            try
            {
                await using (var fs = BackupFiles.CreatePrivate(tmp))
                    summary = await DumpFile.WriteAsync(db, fs, key.Bytes(), now, ct);          // the base's encrypted format, the only one that is written (decision 134)
                hex = await BackupFiles.HashAsync(tmp, ct);
                File.Move(tmp, final, overwrite: true);
                BackupFiles.WritePrivate(BackupFiles.HashPath(final), BackupRules.HashLine(hex, Path.GetFileName(final)));
            }
            catch (Exception e) when (e is not OperationCanceledException)
            {
                log.LogError(e, "Backup failed.");
                return await FailAsync("dump_failed", e.Message, ct);
            }
            finally { if (File.Exists(tmp)) File.Delete(tmp); }

            // The dump is good from here on: it is recorded and the retention runs whatever the key files do, so a lasting trouble with them never costs a full dump every hour that nothing takes away again (BIH-07).
            var removed = BackupFiles.Prune(paths.Dir, now, cfg.KeepDays);
            var size = new FileInfo(final).Length;
            await SafeAsync(() => status.BackupOkAsync(now, Path.GetFileName(final), size, hex, CancellationToken.None));
            log.LogInformation("Backup written: {File} ({Bytes} bytes, {Rows} rows){Removed}", Path.GetFileName(final), size, summary.TotalRows, removed > 0 ? $", {removed} old removed" : "");
            string? keyProblem = null;
            try { await WriteKeyFilesAsync(cfg, ct); }
            catch (Exception e) when (e is not OperationCanceledException)
            {
                log.LogError(e, "Backup written, but its key files could not be.");
                keyProblem = e.Message;
                await SafeAsync(() => status.BackupFailedAsync("key_files", keyProblem, CancellationToken.None));          // the dump stays the last good one; the status says what is wrong with the key files
            }
            await CopyToTargetAsync(cfg, ct);          // never throws (but for a cancel): the local backup is done
            return keyProblem is null ? BackupOutcome.Done(Path.GetFileName(final), size) : BackupOutcome.KeyFilesFailed(Path.GetFileName(final), size, keyProblem);
        }
        finally { _gate.Release(); }
    }

    private async Task<BackupOutcome> FailAsync(string code, string? detail, CancellationToken ct)
    {
        await SafeAsync(() => status.BackupFailedAsync(code, detail, CancellationToken.None));
        return BackupOutcome.Failed(code, detail);
    }

    /// <summary>A status that cannot be written is logged and never a failure of what it reports.</summary>
    private async Task SafeAsync(Func<Task> write)
    {
        try { await write(); }
        catch (Exception e) when (e is NpgsqlException or InvalidOperationException) { log.LogWarning(e, "The status of the backup could not be written."); }
    }

    // ---- the key files ----

    /// <summary>
    /// What is done with the secret key in the folder: the plain copy (<c>secret.key</c>) only when the setting says so and taken away when it does not; the wrapped key (<c>secret.key.wrapped</c>) whenever a recovery key is confirmed (worthless without that key).
    /// The same at the second target. Called by every run and, at once, when the owner switches the copy or confirms a key.
    /// </summary>
    public async Task SyncKeyFilesAsync(CancellationToken ct = default)
    {
        await _gate.WaitAsync(ct);
        try
        {
            var cfg = await settings.ReadAsync(ct);
            try { BackupFiles.EnsureFolder(paths.Dir); } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { /* FolderProblem says it */ }
            if (BackupFiles.FolderProblem(paths.Dir) is null) await WriteKeyFilesAsync(cfg, ct);
            await CopyKeyFilesOnlyAsync(cfg, ct);
        }
        finally { _gate.Release(); }
    }

    private async Task WriteKeyFilesAsync(BackupConfig cfg, CancellationToken ct)
    {
        var plain = Path.Combine(paths.Dir, BackupRules.KeyName);
        if (cfg.KeyCopy)
        {
            var content = BackupFiles.KeyFileContent(key);
            if (!File.Exists(plain) || !File.ReadAllBytes(plain).AsSpan().SequenceEqual(content)) BackupFiles.WritePrivate(plain, content);
        }
        else if (File.Exists(plain)) File.Delete(plain);
        if (await recovery.ConfirmedAsync(ct) is { } wrapped)
        {
            var file = RecoveryKey.ToFile(wrapped, BackupRules.WrapFormat);
            var path = Path.Combine(paths.Dir, BackupRules.WrappedName);
            if (!File.Exists(path) || !File.ReadAllBytes(path).AsSpan().SequenceEqual(file)) BackupFiles.WritePrivate(path, file);
        }
    }

    // ---- the second target ----

    /// <summary>
    /// Takes the plain key (<c>secret.key</c>) away from a second target that is no longer the target (the owner changed the folder or cleared it). The dumps and everything else there stay. Called AFTER the new setting is stored, and it waits for a run that is
    /// still going (which read the old setting), so nothing writes the key there again. True when the folder was reached and holds no plain key now; false when it could not be reached (the key may still lie there). The same folder as the target of now is left alone.
    /// </summary>
    public async Task<bool> ForgetKeyAtAsync(string oldPath, CancellationToken ct = default)
    {
        await _gate.WaitAsync(ct);
        try
        {
            var cfg = await settings.ReadAsync(ct);
            if (BackupRules.SamePath(cfg.CopyPath, oldPath)) return true;          // it is the target again: the sync of the key files says what lies there
            if (BackupRules.CopyPathProblem(oldPath, paths.Dir, paths.DataDir) is not null) return true;          // never ours (a path the rules refuse is not touched)
            await _copyGate.WaitAsync(ct);
            try
            {
                await using var target = await OpenTargetAsync(oldPath, ct);
                if ((await target.ListAsync(ct)).Any(f => f.Name == BackupRules.KeyName)) await target.DeleteAsync(BackupRules.KeyName, ct);
                return true;
            }
            catch (Exception e) when (e is BackupTargetException or IOException or UnauthorizedAccessException)
            {
                log.LogWarning("The old second target {Target} could not be reached: its plain key (if any) may still lie there: {Message}", oldPath, e.Message);
                return false;
            }
            finally { _copyGate.Release(); }
        }
        finally { _gate.Release(); }
    }

    /// <summary>
    /// The second target is the base's <see cref="FolderTarget"/> (decision 134): it touches only OUR names (a dump of either form, the checksum of one, <c>secret.key</c>, <c>secret.key.wrapped</c>), so a share with other files stays safe. Its faults get the codes the page has texts for
    /// (<c>copy_folder_missing</c>, <c>copy_folder_not_writable</c>) and name the folder, which is the owner's own setting. The base's target never lists or deletes a <c>.tmp</c>: the leftover of a copy that was cut off is replaced by the next copy of the same dump.
    /// </summary>
    private static async Task<FolderTarget> OpenTargetAsync(string dir, CancellationToken ct)
    {
        var target = new FolderTarget(dir, OwnsName);
        try { await target.OpenAsync(ct); }
        catch (BackupTargetException e)
        {
            await target.DisposeAsync();
            throw e.Code switch
            {
                "folder_missing" => new BackupTargetException("copy_folder_missing", dir),
                "folder_not_writable" => new BackupTargetException("copy_folder_not_writable", dir),
                _ => e,
            };
        }
        return target;
    }

    private static bool OwnsName(string name) =>
        BackupRules.ParseDumpTime(name) is not null || (name.EndsWith(BackupRules.HashSuffix, StringComparison.Ordinal) && BackupRules.ParseDumpTime(name[..^BackupRules.HashSuffix.Length]) is not null)
        || name == BackupRules.KeyName || name == BackupRules.WrappedName;

    private async Task CopyKeyFilesOnlyAsync(BackupConfig cfg, CancellationToken ct)
    {
        if (cfg.CopyPath is null) return;
        await _copyGate.WaitAsync(ct);
        try
        {
            if (BackupRules.CopyPathProblem(cfg.CopyPath, paths.Dir, paths.DataDir) is not null) return;
            try
            {
                await using var target = await OpenTargetAsync(cfg.CopyPath, ct);
                var remote = (await target.ListAsync(ct)).ToDictionary(f => f.Name, f => f.Bytes, StringComparer.Ordinal);
                await SyncKeysAtTargetAsync(target, cfg, remote, ct);
            }
            catch (Exception e) when (e is BackupTargetException or IOException or UnauthorizedAccessException) { log.LogWarning("Second target {Target}: its key files could not be matched: {Message}", cfg.CopyPath, e.Message); }
        }
        finally { _copyGate.Release(); }
    }

    private async Task CopyToTargetAsync(BackupConfig cfg, CancellationToken ct)
    {
        if (cfg.CopyPath is null) return;
        await _copyGate.WaitAsync(ct);
        try
        {
            if (BackupRules.CopyPathProblem(cfg.CopyPath, paths.Dir, paths.DataDir) is { } bad)
            {
                await SafeAsync(() => status.CopyFailedAsync(cfg.CopyPath, bad, cfg.CopyPath, CancellationToken.None));
                return;
            }
            try
            {
                var report = await SyncTargetAsync(cfg, ct);
                await SafeAsync(() => status.CopyOkAsync(clock.GetUtcNow(), cfg.CopyPath, CancellationToken.None));
                log.LogInformation("Second target {Target}: {Report}", cfg.CopyPath, report);
            }
            catch (Exception e) when (e is not OperationCanceledException)
            {
                var (code, detail) = e is BackupTargetException t ? (t.Code.StartsWith("copy_", StringComparison.Ordinal) ? t.Code : "copy_failed", t.Message) : ("copy_failed", e is IOException or UnauthorizedAccessException ? e.Message : e.GetType().Name + ": " + e.Message);
                await SafeAsync(() => status.CopyFailedAsync(cfg.CopyPath, code, detail, CancellationToken.None));
                log.LogWarning("Second target {Target} not reached or not written: {Code}. The local backup is fine, the next run catches up.", cfg.CopyPath, code);
            }
        }
        finally { _copyGate.Release(); }
    }

    /// <summary>
    /// Matches the second target with the folder: the dumps that are missing (inside the retention, newest first; one that is there counts only when its size AND its checksum file match), each READ BACK and compared (a file that did not arrive intact is deleted there and
    /// fails the match), the key files, then the same retention (the newest dump at the target stays, files of others stay).
    /// </summary>
    private async Task<string> SyncTargetAsync(BackupConfig cfg, CancellationToken ct)
    {
        var now = clock.GetUtcNow();
        await using var target = await OpenTargetAsync(cfg.CopyPath!, ct);
        var remote = (await target.ListAsync(ct)).ToDictionary(f => f.Name, f => f.Bytes, StringComparer.Ordinal);
        await target.CleanLeftoversAsync(TimeSpan.FromHours(6), ct);          // the .tmp of ours that a cut-off copy left (base decision 799); a copy that still runs is younger than that

        var local = BackupFiles.Dumps(paths.Dir);
        var gone = BackupRules.DumpsToDelete(local.Select(f => (f.Name, f.When)), now, cfg.KeepDays).ToHashSet(StringComparer.Ordinal);          // the dumps the retention takes away are not copied
        var uploaded = 0;
        foreach (var f in local.Where(f => !gone.Contains(f.Name)))
        {
            var name = f.Name;
            var hashBytes = await File.ReadAllBytesAsync(await BackupFiles.EnsureHashFileAsync(f.Path, ct), ct);
            if (remote.TryGetValue(name, out var size) && size == f.Bytes && remote.ContainsKey(name + BackupRules.HashSuffix)
                && await target.ReadAsync(name + BackupRules.HashSuffix, ct) is { } there && there.AsSpan().SequenceEqual(hashBytes)) continue;
            var expected = BackupRules.ParseHash(hashBytes);
            if (expected != await BackupFiles.HashAsync(f.Path, ct)) throw new BackupTargetException("copy_local_bad", name);          // a damaged local dump is not copied
            await using (var fs = File.OpenRead(f.Path)) await target.PutAsync(name, fs, ct);
            await VerifyAtTargetAsync(target, name, expected, ct);
            await target.PutAsync(name + BackupRules.HashSuffix, new MemoryStream(hashBytes), ct);
            remote[name] = f.Bytes;
            remote[name + BackupRules.HashSuffix] = hashBytes.Length;
            uploaded++;
        }

        await SyncKeysAtTargetAsync(target, cfg, remote, ct);

        var remoteDumps = remote.Select(kv => (Name: kv.Key, When: BackupRules.ParseDumpTime(kv.Key))).Where(x => x.When is not null).Select(x => (x.Name, When: x.When!.Value)).ToList();
        var removed = 0;
        foreach (var old in BackupRules.DumpsToDelete(remoteDumps, now, cfg.KeepDays))
        {
            await target.DeleteAsync(old, ct);
            if (remote.ContainsKey(old + BackupRules.HashSuffix)) await target.DeleteAsync(old + BackupRules.HashSuffix, ct);
            removed++;
        }
        return $"{uploaded} dump(s) copied{(removed > 0 ? $", {removed} old removed" : "")}";
    }

    private async Task SyncKeysAtTargetAsync(IBackupTarget target, BackupConfig cfg, Dictionary<string, long> remote, CancellationToken ct)
    {
        if (cfg.KeyCopy)
        {
            var content = BackupFiles.KeyFileContent(key);
            if (!remote.ContainsKey(BackupRules.KeyName) || !(await target.ReadAsync(BackupRules.KeyName, ct))!.AsSpan().SequenceEqual(content)) await target.PutAsync(BackupRules.KeyName, new MemoryStream(content), ct);
        }
        else if (remote.ContainsKey(BackupRules.KeyName))
        {
            await target.DeleteAsync(BackupRules.KeyName, ct);          // switched off: the old plain copy at the target goes too
            remote.Remove(BackupRules.KeyName);
        }
        if (await recovery.ConfirmedAsync(ct) is { } wrapped)
        {
            var file = RecoveryKey.ToFile(wrapped, BackupRules.WrapFormat);
            if (!remote.ContainsKey(BackupRules.WrappedName) || !(await target.ReadAsync(BackupRules.WrappedName, ct))!.AsSpan().SequenceEqual(file)) await target.PutAsync(BackupRules.WrappedName, new MemoryStream(file), ct);
        }
    }

    /// <summary>Reads the uploaded file back from the target and compares the checksum; a difference deletes it there and fails the match.</summary>
    public static async Task VerifyAtTargetAsync(IBackupTarget target, string name, string expected, CancellationToken ct)
    {
        string? actual = null;
        await using (var stream = await target.OpenReadAsync(name, ct))
            if (stream is not null) actual = Convert.ToHexStringLower(await SHA256.HashDataAsync(stream, ct));
        if (actual == expected) return;
        await target.DeleteAsync(name, ct);
        throw new BackupTargetException("copy_mismatch", name);
    }

    // ---- the weekly restore test ----

    /// <summary>Whether the test is due: none ran yet, or the last one is a week old.</summary>
    public static bool RestoreTestDue(BackupStatusRow row, DateTimeOffset now) => row.RestoreAt is not { } at || at < now - TestEvery;

    /// <summary>
    /// The newest dump of the folder is checked against its checksum and read back into a THROW-AWAY SCHEMA of the same database (the connection of the test has only that schema on its search path, so the migrator and the reader work there and never in the real one;
    /// a schema and not a database because the database user may not create databases). The rows of each table must equal the dump's, and every sealed value must open with the key of this server. The schema is dropped in every case, also after an error. The result is a status.
    /// </summary>
    public async Task<(bool Ok, string? Code)> RestoreTestAsync(CancellationToken ct = default)
    {
        var schema = "julos_restore_test_" + Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(6));
        NpgsqlDataSource? scratch = null;
        var created = false;
        try
        {
            var dump = BackupFiles.Dumps(paths.Dir).FirstOrDefault() ?? throw new BackupException("no_dump", "There is no dump in the folder.");
            var hashFile = BackupFiles.HashPath(dump.Path);
            if (!File.Exists(hashFile)) throw new BackupException("checksum_missing", dump.Name);
            if (BackupRules.ParseHash(await File.ReadAllBytesAsync(hashFile, ct)) != await BackupFiles.HashAsync(dump.Path, ct)) throw new BackupException("checksum_bad", dump.Name);

            await using (var create = db.CreateCommand($"create schema {schema}")) await create.ExecuteNonQueryAsync(ct);
            created = true;
            scratch = Database.Create(new NpgsqlConnectionStringBuilder(database.Connection) { SearchPath = schema }.ConnectionString, database.PasswordFile);
            var box = new SecretBox(key.Text);
            DumpSummary summary;
            await using (var reader = await DumpFile.OpenAsync(dump.Path, key.Bytes(), ct))          // by the header of the file: the encrypted format, or the OLD one (read-only)
                summary = await DbDump.RestoreAsync(scratch, reader.Reader, replace: false, JulOSHost.AllMigrations, beforeCommit: async (conn, tx, token) =>
                {
                    await reader.VerifiedAsync();          // the text can end before the last record is checked
                    var sealedValues = await SealedColumns.CheckAsync(conn, tx, box, token);
                    if (!sealedValues.Ok) throw new BackupException("sealed_unreadable", $"{sealedValues.Unreadable} of {sealedValues.Total} sealed values do not open with the key of this server.");
                }, ct: ct);
            foreach (var (table, rows) in summary.Rows)
            {
                await using var count = scratch.CreateCommand($"select count(*) from {table}");          // a name the reader checked against the tables of the database
                var found = (long)(await count.ExecuteScalarAsync(ct))!;
                if (found != rows) throw new BackupException("rows_differ", $"{table}: {found} instead of {rows} rows.");
            }
            await SafeAsync(() => status.RestoreTestAsync(clock.GetUtcNow(), true, summary.TotalRows, null, null, CancellationToken.None));
            log.LogInformation("Restore test passed: {File}, {Rows} rows in {Tables} tables.", dump.Name, summary.TotalRows, summary.Rows.Count);
            return (true, null);
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            var code = e is BackupException b ? b.Code : "restore_failed";
            await SafeAsync(() => status.RestoreTestAsync(clock.GetUtcNow(), false, null, code, e is BackupException or NpgsqlException or IOException ? e.Message : e.GetType().Name + ": " + e.Message, CancellationToken.None));
            log.LogError(e, "Restore test failed: the backup may not restore like this (docs/BACKUP.md).");
            return (false, code);
        }
        finally
        {
            if (scratch is not null) await scratch.DisposeAsync();
            if (created)
                try { await using var drop = db.CreateCommand($"drop schema {schema} cascade"); await drop.ExecuteNonQueryAsync(CancellationToken.None); }
                catch (Exception e) { log.LogError(e, "The throw-away schema {Schema} of the restore test could not be dropped: remove it by hand.", schema); }
        }
    }
}

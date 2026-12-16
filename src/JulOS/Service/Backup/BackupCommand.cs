using System.Globalization;
using System.Text;
using Base.Accounts;
using Base.Data;
using Base.Web;
using Base.Web.Backup;
using Microsoft.Extensions.Logging.Abstractions;
using Npgsql;

namespace JulOS.Backup;

/// <summary>
/// The command <c>backup</c> of the container (docs/BACKUP.md):
/// <code>
///   dotnet JulOS.dll backup create
///   dotnet JulOS.dll backup restore FILE [--recovery-key | --recovery-key-file F | --key F] [--force]
/// </code>
/// <b>create</b> makes one backup like the daily run does. <b>restore</b> reads a dump back, SAFELY (the owner's requirement): the current key file and the database stay as they are until the restore has succeeded AND every sealed value of the restored database opens with the key
/// that is to apply. Order: the dump and its <c>.sha256</c> are checked (a mismatch is refused); the key is unwrapped (a wrong recovery key ends it, nothing changed); the restore runs in ONE transaction, in it every sealed value (<see cref="SealedColumns"/>) is opened with the
/// candidate key (one that does not open takes everything back, exit 3); the new key is written as <c>secret.key.new</c> (0600) before the commit; after the commit the old key is kept as <c>secret.key.before-restore-&lt;UTC&gt;</c> and the new one is renamed into place.
/// With no key given the key of this server applies (the restore of the same installation). A database that is not empty is replaced only with <c>--force</c>. The server should not run during a restore.
/// <para>
/// <b>Exit codes</b>, each with ONE meaning (a script may act on it): <b>0</b> done; <b>1</b> refused or failed, nothing was changed; <b>2</b> wrong call, nothing was changed; <b>3</b> the key does not fit the dump, everything was taken back, the database and the key file are as they were;
/// <b>4</b> the database IS restored (committed) but the key could not be put in place: the key of the backup waits as <c>secret.key.new</c> and must be renamed by hand before the server starts; run no restore again.
/// </para>
/// The connection and the folders are the base's (<c>BASE_DB</c>, <c>BASE_DB_PASSWORD_FILE</c>, <c>BASE_DATA</c>); no new setting (OPS-03).
/// </summary>
public static class BackupCommand
{
    public const string Name = "backup";
    public const int ExitDone = 0, ExitRefused = 1, ExitWrongCall = 2, ExitKeyDoesNotFit = 3, ExitKeyNotInPlace = 4;
    private const string Usage = "usage: dotnet JulOS.dll backup create | restore FILE [--recovery-key | --recovery-key-file FILE | --key FILE] [--force]";

    private sealed class SealedUnreadableException(SealedColumns.Report report) : Exception("sealed values do not open")
    {
        public SealedColumns.Report Report { get; } = report;
    }

    /// <param name="env">Reads a setting; a parameter so a test does not change the environment of the whole process.</param>
    /// <param name="readSecret">Asks for the recovery key without showing it (a terminal); null: the default, which hides the typing when there is a terminal and reads a line otherwise.</param>
    /// <param name="paths">For a test: the folders; null: the folder inside the data folder and the data folder of the settings.</param>
    public static async Task<int> RunAsync(string[] args, Func<string, string?> env, TextWriter output, TextWriter error, Func<string>? readSecret = null, BackupPaths? paths = null)
    {
        if (args.Length == 0 || args[0] is not ("create" or "restore")) { await error.WriteLineAsync(Usage); return ExitWrongCall; }
        try
        {
            var connection = env("BASE_DB") is { Length: > 0 } given ? given : BaseApp.DefaultConnection;
            await using var db = Database.Create(connection, env("BASE_DB_PASSWORD_FILE"));
            var dataDir = env("BASE_DATA") ?? "data";
            return args[0] == "create"
                ? await CreateAsync(db, connection, env, dataDir, paths ?? BackupPaths.For(dataDir), output, error)
                : await RestoreAsync(db, args[1..], env, dataDir, output, error, readSecret ?? ReadSecret);
        }
        catch (Exception e) when (e is BackupException or InvalidOperationException or IOException or UnauthorizedAccessException or NpgsqlException)
        {
            await error.WriteLineAsync("backup: nothing was changed: " + e.Message);
            return ExitRefused;
        }
    }

    /// <summary>The key that applies now (the setting for tests, else the key file), or null when there is none: unlike the base's <c>ResolveKey</c> this never makes a new one.</summary>
    internal static string? CurrentKey(Func<string, string?> env, string dataDir)
    {
        if (!string.IsNullOrWhiteSpace(env("BASE_SECRET_KEY"))) return env("BASE_SECRET_KEY")!.Trim();
        var path = Path.Combine(dataDir, SecretBox.KeyFileName);
        return File.Exists(path) ? File.ReadAllText(path).Trim() : null;
    }

    private static async Task<int> CreateAsync(NpgsqlDataSource db, string connection, Func<string, string?> env, string dataDir, BackupPaths paths, TextWriter output, TextWriter error)
    {
        var key = CurrentKey(env, dataDir);
        if (key is null) { await error.WriteLineAsync($"backup: there is no secret key in {dataDir}: nothing to back up with."); return ExitRefused; }
        var runner = new BackupRunner(db, paths, new BackupKey(key), new BackupSettings(db), new BackupStatusStore(db), new RecoveryStore(db), new BackupDatabase(connection, env("BASE_DB_PASSWORD_FILE")), TimeProvider.System, NullLogger<BackupRunner>.Instance);
        var outcome = await runner.RunAsync();
        if (!outcome.Ok) { await error.WriteLineAsync($"backup: failed ({outcome.Code}){(outcome.Detail is null ? "" : ": " + outcome.Detail)}"); return ExitRefused; }
        await output.WriteLineAsync($"backup written: {Path.Combine(paths.Dir, outcome.File!)} ({outcome.Bytes} bytes)");
        if (await new BackupStatusStore(db).GetAsync() is { CopyOk: false } failed) await error.WriteLineAsync($"warning: the second target {failed.CopyTarget} failed ({failed.CopyError}); the local backup is fine.");
        return ExitDone;
    }

    private static async Task<int> RestoreAsync(NpgsqlDataSource db, string[] args, Func<string, string?> env, string dataDir, TextWriter output, TextWriter error, Func<string> readSecret)
    {
        string? file = null, keyFile = null, recoveryFile = null;
        bool force = false, recovery = false;
        for (var i = 0; i < args.Length; i++)
        {
            if (args[i] == "--force") force = true;
            else if (args[i] == "--key" && i + 1 < args.Length && keyFile is null) keyFile = args[++i];
            else if (args[i] == "--recovery-key") recovery = true;
            else if (args[i] == "--recovery-key-file" && i + 1 < args.Length && recoveryFile is null) { recovery = true; recoveryFile = args[++i]; }
            else if (!args[i].StartsWith("--", StringComparison.Ordinal) && file is null) file = args[i];
            else { await error.WriteLineAsync($"unknown or repeated argument: {args[i]}\n{Usage}"); return ExitWrongCall; }
        }
        if (file is null || (recovery && keyFile is not null)) { await error.WriteLineAsync(Usage); return ExitWrongCall; }
        if (!File.Exists(file)) { await error.WriteLineAsync("backup: the file does not exist: " + file); return ExitRefused; }

        // 1. the dump against its checksum (a dump that does not match its .sha256 is never read)
        var hashFile = file + BackupRules.HashSuffix;
        if (File.Exists(hashFile))
        {
            var expected = BackupRules.ParseHash(await File.ReadAllBytesAsync(hashFile));
            if (expected.Length == 0 || expected != await BackupFiles.HashAsync(file)) { await error.WriteLineAsync($"backup: the checksum of {Path.GetFileName(file)} does not match its .sha256 file (the dump is damaged or changed). Nothing was changed."); return ExitRefused; }
            await output.WriteLineAsync("checksum: ok");
        }
        else await output.WriteLineAsync("warning: no .sha256 file beside the dump; only its end marker tells it is whole.");

        // 2. the key that is to apply, before anything is changed
        var envKey = string.IsNullOrWhiteSpace(env("BASE_SECRET_KEY")) ? null : env("BASE_SECRET_KEY")!.Trim();
        var current = CurrentKey(env, dataDir);
        var wrappedPath = Path.Combine(Path.GetDirectoryName(Path.GetFullPath(file))!, BackupRules.WrappedName);
        if (keyFile is null && !recovery && current is null && File.Exists(wrappedPath)) recovery = true;          // no key here at all, but a wrapped one beside the dump: ask for the recovery key
        string candidate;
        if (keyFile is not null)
        {
            if (!File.Exists(keyFile)) { await error.WriteLineAsync("backup: the key file does not exist: " + keyFile); return ExitRefused; }
            candidate = (await File.ReadAllTextAsync(keyFile)).Trim();
        }
        else if (recovery)
        {
            if (!File.Exists(wrappedPath)) { await error.WriteLineAsync($"backup: {BackupRules.WrappedName} is not beside the dump ({wrappedPath}). Fetch it with the dump from the backup folder or the second target."); return ExitRefused; }
            var text = recoveryFile is not null ? await File.ReadAllTextAsync(recoveryFile) : readSecret();
            var parsed = RecoveryKey.Parse(text);
            if (parsed is null) { await error.WriteLineAsync("backup: that is not a recovery key (52 characters in groups of four, as the backup page showed it). Nothing was changed."); return ExitRefused; }
            var wrapped = RecoveryKey.FromFile(await File.ReadAllBytesAsync(wrappedPath), BackupRules.WrapFormat);
            var secret = wrapped is null ? null : RecoveryKey.Unwrap(wrapped, parsed, BackupRules.WrapFormat);
            if (secret is null) { await error.WriteLineAsync("backup: the recovery key does not fit this file (a typing mistake, or the key of another backup). Nothing was changed."); return ExitRefused; }
            candidate = Convert.ToBase64String(secret);
        }
        else if (current is not null) candidate = current;
        else { await error.WriteLineAsync($"backup: this server has no key ({dataDir}) and none was given: use --recovery-key or --key FILE."); return ExitWrongCall; }
        SecretBox box;
        try { box = new SecretBox(candidate); }
        catch (InvalidOperationException e) { await error.WriteLineAsync("backup: " + e.Message); return ExitRefused; }
        var needsKeyFile = current is null || candidate != current;
        if (needsKeyFile && envKey is not null) { await error.WriteLineAsync("backup: BASE_SECRET_KEY is set and applies before any key file: set it to the key of the backup instead."); return ExitRefused; }

        // 3. the restore with the check of every sealed value inside its transaction, and the new key written before the commit
        var keyPath = Path.Combine(dataDir, SecretBox.KeyFileName);
        var newPath = keyPath + ".new";
        SealedColumns.Report? sealedReport = null;
        var committed = false;
        DumpSummary summary;
        try
        {
            await using var reader = await DumpFile.OpenAsync(file, Convert.FromBase64String(candidate));          // by the header: encrypted (the key opens it here, before anything is changed) or the OLD format
            summary = await DbDump.RestoreAsync(db, reader.Reader, force, JulOSHost.AllMigrations, beforeCommit: async (conn, tx, ct) =>
            {
                await reader.VerifiedAsync();          // the text can end before the last record is checked: nothing commits on an unchecked file
                sealedReport = await SealedColumns.CheckAsync(conn, tx, box, ct);
                if (!sealedReport.Ok) throw new SealedUnreadableException(sealedReport);
                if (needsKeyFile) BackupFiles.WritePrivate(newPath, Encoding.ASCII.GetBytes(candidate + "\n"));          // a failure here takes the restore back too
            });
            committed = true;
        }
        catch (BackupException e) when (e.Code == "file_key")
        {
            await error.WriteLineAsync("backup: STOPPED: the dump does not open with the key that was to apply (a wrong key, or the file is damaged). The database and the key file are as they were.");
            return ExitKeyDoesNotFit;
        }
        catch (SealedUnreadableException e)
        {
            await error.WriteLineAsync($"backup: STOPPED: {e.Report.Unreadable} of {e.Report.Total} sealed values of the dump do not open with the key that was to apply. The key does not belong to this dump. The database and the key file are as they were.");
            foreach (var (name, (total, bad)) in e.Report.Columns.Where(c => c.Value.Unreadable > 0)) await error.WriteLineAsync($"  {name}: {bad} of {total}");
            return ExitKeyDoesNotFit;
        }
        finally
        {
            if (!committed && File.Exists(newPath)) File.Delete(newPath);
        }

        // 4. the key: the old one is kept, the new one is renamed into place
        if (needsKeyFile)
        {
            var hadOld = File.Exists(keyPath);
            try
            {
                if (hadOld) BackupFiles.WritePrivate(keyPath + ".before-restore-" + TimeProvider.System.GetUtcNow().ToString("yyyyMMdd'T'HHmmss'Z'", CultureInfo.InvariantCulture), await File.ReadAllBytesAsync(keyPath));
                File.Move(newPath, keyPath, overwrite: true);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                await error.WriteLineAsync($"backup: ATTENTION: the database is restored, but the key could not be put in place ({e.Message}). The key of the backup waits in {newPath}: rename it to {keyPath} by hand.");
                return ExitKeyNotInPlace;
            }
            await output.WriteLineAsync("key: the key of the backup is in place" + (hadOld ? "; the old one is kept as secret.key.before-restore-*" : ""));
        }
        else await output.WriteLineAsync("key: the key of this server applies and stays.");
        await output.WriteLineAsync("| table | rows |");
        await output.WriteLineAsync("|---|---|");
        foreach (var (table, rows) in summary.Rows.OrderBy(r => r.Key, StringComparer.Ordinal)) await output.WriteLineAsync($"| {table} | {rows} |");
        await output.WriteLineAsync($"restored: {summary.TotalRows} rows in {summary.Rows.Count} tables; sealed values that open: {sealedReport!.Total} of {sealedReport.Total}.");
        await output.WriteLineAsync("restore: ok");
        return ExitDone;
    }

    /// <summary>Asks for the recovery key and hides what is typed when there is a terminal; reads a line otherwise.</summary>
    private static string ReadSecret()
    {
        Console.Error.Write("recovery key: ");
        if (Console.IsInputRedirected) return Console.ReadLine() ?? "";
        var sb = new StringBuilder();
        for (ConsoleKeyInfo k; (k = Console.ReadKey(true)).Key != ConsoleKey.Enter;)
        {
            if (k.Key == ConsoleKey.Backspace) { if (sb.Length > 0) sb.Length--; }
            else if (!char.IsControl(k.KeyChar)) sb.Append(k.KeyChar);
        }
        Console.Error.WriteLine();
        return sb.ToString();
    }
}

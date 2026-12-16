using System.Security.Cryptography;
using System.Text;

namespace JulOS.Backup;

/// <summary>
/// The files of the backup folder (docs/BACKUP.md): every file the server writes there is private (0600) and is written under a temporary name and renamed at the end, so a run that is cut off never leaves something that looks like a dump. The server makes the folder itself
/// (<see cref="EnsureFolder"/>, private), and it touches only files with ITS names: a dump with a time in its name, the checksum of one, <c>secret.key</c> and <c>secret.key.wrapped</c>.
/// </summary>
public static class BackupFiles
{
    /// <summary>A new private file (0600 where the system knows modes). An old one of the same name goes first, so the mode of the new one is ours.</summary>
    public static FileStream CreatePrivate(string path)
    {
        if (File.Exists(path)) File.Delete(path);
        var options = new FileStreamOptions { Mode = FileMode.CreateNew, Access = FileAccess.Write, Share = FileShare.None };
        if (!OperatingSystem.IsWindows()) options.UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite;
        return new FileStream(path, options);
    }

    /// <summary>Writes a small file under a temporary name and renames it over the target.</summary>
    public static void WritePrivate(string dest, byte[] content)
    {
        var tmp = dest + ".tmp";
        try
        {
            using (var fs = CreatePrivate(tmp)) fs.Write(content);
            File.Move(tmp, dest, overwrite: true);
        }
        finally { if (File.Exists(tmp)) File.Delete(tmp); }
    }

    /// <summary>The SHA-256 (hex, lower case) of a file.</summary>
    public static async Task<string> HashAsync(string path, CancellationToken ct = default)
    {
        await using var fs = File.OpenRead(path);
        return Convert.ToHexStringLower(await SHA256.HashDataAsync(fs, ct));
    }

    /// <summary>Makes the backup folder (and the data folder above it) when it is not there, private (0700 where the system knows modes). A folder that exists is left as it is.</summary>
    public static void EnsureFolder(string dir)
    {
        if (Directory.Exists(dir)) return;
        if (OperatingSystem.IsWindows()) Directory.CreateDirectory(dir);
        else Directory.CreateDirectory(dir, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
    }

    /// <summary>Why the folder does not do, as a code (<c>folder_missing</c>, <c>folder_not_writable</c>), or null. It never creates the folder (see <see cref="EnsureFolder"/>); it writes and deletes a small test file.</summary>
    public static string? FolderProblem(string dir)
    {
        if (!Directory.Exists(dir)) return "folder_missing";
        var probe = Path.Combine(dir, ".julos-write-test");
        try { File.WriteAllText(probe, ""); File.Delete(probe); return null; }
        catch (Exception e) when (e is UnauthorizedAccessException or IOException) { return "folder_not_writable"; }
    }

    /// <summary>The dumps of the folder, newest first. The time is the one in the name, not the change time, which a copy would change.</summary>
    public static IReadOnlyList<BackupFile> Dumps(string dir)
    {
        if (!Directory.Exists(dir)) return [];
        try
        {
            return [.. Directory.EnumerateFiles(dir, BackupRules.Prefix + "*")          // the encrypted names and the OLD ones (read-only, decision 134); ParseDumpTime keeps only dumps
                .Select(p => BackupRules.ParseDumpTime(Path.GetFileName(p)) is { } t ? new BackupFile(p, t, new FileInfo(p).Length) : null)
                .OfType<BackupFile>().OrderByDescending(x => x.When)];
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return []; }
    }

    public static string HashPath(string dumpPath) => dumpPath + BackupRules.HashSuffix;

    /// <summary>The checksum file beside a dump (made now when an old dump has none).</summary>
    public static async Task<string> EnsureHashFileAsync(string dumpPath, CancellationToken ct = default)
    {
        var path = HashPath(dumpPath);
        if (!File.Exists(path)) WritePrivate(path, BackupRules.HashLine(await HashAsync(dumpPath, ct), Path.GetFileName(dumpPath)));
        return path;
    }

    /// <summary>Takes away the dumps older than <paramref name="keepDays"/>, with their checksum files; the newest is never taken away, and a file that is no dump never. Returns how many dumps went. Leftovers of a run that was cut off (our <c>.tmp</c> names, an hour old) go too.</summary>
    public static int Prune(string dir, DateTimeOffset now, int keepDays)
    {
        var removed = 0;
        var dumps = Dumps(dir);
        foreach (var name in BackupRules.DumpsToDelete(dumps.Select(f => (f.Name, f.When)), now, keepDays))          // the base's retention with JulOS's policy
        {
            var f = dumps.First(d => d.Name == name);
            File.Delete(f.Path);
            if (File.Exists(HashPath(f.Path))) File.Delete(HashPath(f.Path));
            removed++;
        }
        try
        {
            foreach (var p in Directory.EnumerateFiles(dir).Where(p => BackupRules.IsOurTemporary(Path.GetFileName(p)) && File.GetLastWriteTimeUtc(p) < now.UtcDateTime.AddHours(-1))) File.Delete(p);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { /* a leftover that cannot be removed is not a failure of the run */ }
        return removed;
    }

    /// <summary>
    /// The state of the checksum of a dump WITHOUT reading the dump (a visit of the page must not read every dump: they are hundreds of MB each, PERF-01): <c>missing</c> (no file beside it), <c>bad</c> (the file is not a checksum or cannot be read) or <c>recorded</c>
    /// (a checksum was written when the dump was made; whether the dump still matches is for <see cref="ChecksumStateAsync"/>, which the copy to the second target, the restore test and the restore run).
    /// </summary>
    public static string RecordedState(string dumpPath)
    {
        var hashFile = HashPath(dumpPath);
        if (!File.Exists(hashFile)) return "missing";
        try { return BackupRules.ParseHash(File.ReadAllBytes(hashFile)).Length > 0 ? "recorded" : "bad"; }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return "bad"; }
    }

    /// <summary>The state of the checksum of a dump, read in full: <c>ok</c>, <c>missing</c> (no file beside it) or <c>bad</c> (the file does not match, or cannot be read).</summary>
    public static async Task<string> ChecksumStateAsync(string dumpPath, CancellationToken ct = default)
    {
        var hashFile = HashPath(dumpPath);
        if (!File.Exists(hashFile)) return "missing";
        try
        {
            var expected = BackupRules.ParseHash(await File.ReadAllBytesAsync(hashFile, ct));
            return expected.Length > 0 && expected == await HashAsync(dumpPath, ct) ? "ok" : "bad";
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return "bad"; }
    }

    /// <summary>The key as the file <c>secret.key</c> holds it: the Base64 text and a line break.</summary>
    public static byte[] KeyFileContent(BackupKey key) => Encoding.ASCII.GetBytes(key.Text + "\n");
}

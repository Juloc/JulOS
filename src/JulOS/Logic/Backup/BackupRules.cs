using System.Globalization;
using System.Text;

namespace JulOS.Backup;

/// <summary>
/// The pure rules of the backup: the names of the files, the checksum line, the time of the next run, the paths a second target may have (docs/BACKUP.md). No file is opened here.
/// </summary>
public static class BackupRules
{
    public const string Prefix = "julos-db-", EncryptedSuffix = ".sql.gz.enc", HashSuffix = ".sha256", KeyName = "secret.key", WrappedName = "secret.key.wrapped";
    /// <summary>How the wrapped key is written (decision 134): the file format of the old JulOS, which never changes; the code is the base's <see cref="Base.Web.Backup.RecoveryKey"/>.</summary>
    public static readonly Base.Web.Backup.KeyWrapFormat WrapFormat = new("JULOS-KEY-WRAP 1", "julos-key-wrap-v1");
    private const string Stamp = "yyyyMMdd'T'HHmmss'Z'";

    /// <summary>
    /// OLD FORMAT (read-only, decision 134): the name of a dump before the file was encrypted, <c>julos-db-20261207T020005Z.sql.gz</c>, a plain gzip. It is never written again; it is read by name here and by header in <see cref="DumpFile"/>.
    /// Delete it with <see cref="DumpFile.OpenOld"/> in the later slice, once no old file can be left (the retention window plus the newest three).
    /// </summary>
    public const string OldSuffix = ".sql.gz";

    /// <summary>The name of the dump made at <paramref name="now"/>: <c>julos-db-20261207T020005Z.sql.gz.enc</c> (UTC), the file of <see cref="DumpFile.WriteAsync"/>.</summary>
    public static string DumpName(DateTimeOffset now) => Prefix + now.UtcDateTime.ToString(Stamp, CultureInfo.InvariantCulture) + EncryptedSuffix;

    /// <summary>The time a dump's name says (the encrypted name, or the old one), null for every other name (also <c>.tmp</c> and the checksum file).</summary>
    public static DateTimeOffset? ParseDumpTime(string fileName)
    {
        if (!fileName.StartsWith(Prefix, StringComparison.Ordinal)) return null;
        var suffix = fileName.EndsWith(EncryptedSuffix, StringComparison.Ordinal) ? EncryptedSuffix : fileName.EndsWith(OldSuffix, StringComparison.Ordinal) ? OldSuffix : null;
        return suffix is not null && fileName.Length > Prefix.Length + suffix.Length
            && DateTimeOffset.TryParseExact(fileName[Prefix.Length..^suffix.Length], Stamp, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var t) ? t : null;
    }

    /// <summary>A leftover of a run that was cut off: one of OUR names with <c>.tmp</c> at the end (the dump or its checksum), nothing else.</summary>
    public static bool IsOurTemporary(string fileName) =>
        fileName.EndsWith(".tmp", StringComparison.Ordinal) && (ParseDumpTime(fileName[..^4]) is not null || (fileName.EndsWith(HashSuffix + ".tmp", StringComparison.Ordinal) && ParseDumpTime(fileName[..^(HashSuffix.Length + 4)]) is not null)
            || fileName == KeyName + ".tmp" || fileName == WrappedName + ".tmp");

    /// <summary>
    /// The retention of JulOS (decision 134) as the base's policy: <c>backup.keepDays</c> days, EVERY dump inside the window stays (a "Back up now" is not thinned to one a day), and the newest dump stays whatever its age. This is what the rule of JulOS did before the base had a policy
    /// (decision 799 of the base), so nothing changes for the person. A dump dated after <c>now</c> is the one difference: the base keeps it and does not let it count as the newest.
    /// </summary>
    public static Base.Web.Backup.RetentionPolicy Retention(int keepDays) => new(keepDays, NewestKept: 1, EveryInWindow: true);

    /// <summary>The names of the dumps (our names, either form) that the retention takes away.</summary>
    public static IReadOnlyList<string> DumpsToDelete(IEnumerable<(string Name, DateTimeOffset When)> dumps, DateTimeOffset now, int keepDays) =>
        Base.Web.Backup.BackupRetention.ToDelete(dumps.Select(d => new Base.Web.Backup.BackupSet(d.Name, d.When)), now, Retention(keepDays));

    /// <summary>The line of the checksum file, as <c>sha256sum -c</c> reads it: the hex, two spaces, the name of the dump.</summary>
    public static byte[] HashLine(string hex, string dumpName) => Encoding.UTF8.GetBytes($"{hex}  {dumpName}\n");

    /// <summary>The checksum (hex, lower case) of a checksum file, "" when it is not readable as one.</summary>
    public static string ParseHash(byte[] content)
    {
        var first = Encoding.UTF8.GetString(content).Split([' ', '\n', '\r', '\t'], 2, StringSplitOptions.RemoveEmptyEntries).FirstOrDefault()?.Trim().ToLowerInvariant() ?? "";
        return first.Length == 64 && first.All(Uri.IsHexDigit) ? first : "";
    }

    /// <summary>The next time after <paramref name="now"/> that the daily run is due: <paramref name="at"/> on the clock of <paramref name="zone"/>.</summary>
    public static DateTimeOffset NextRun(DateTimeOffset now, TimeZoneInfo zone, TimeOnly at)
    {
        var local = TimeZoneInfo.ConvertTime(now, zone);
        var day = local.Date.Add(at.ToTimeSpan());
        if (new DateTimeOffset(day, zone.GetUtcOffset(day)) <= now) day = day.AddDays(1);
        return new DateTimeOffset(day, zone.GetUtcOffset(day));
    }

    /// <summary>The time of day of a setting (<c>HH:MM</c>, two digits each), or null.</summary>
    public static TimeOnly? ParseTime(string? text) =>
        text is { Length: 5 } && text[2] == ':' && TimeOnly.TryParseExact(text, "HH:mm", CultureInfo.InvariantCulture, DateTimeStyles.None, out var t) ? t : null;

    public static string FormatTime(TimeOnly t) => t.ToString("HH:mm", CultureInfo.InvariantCulture);

    /// <summary>
    /// Why a path cannot be the second target, as a code (<c>backup.copy.*</c>), or null when it may be: absolute, no <c>..</c>, not the folder of the dumps or inside it, not the data folder of the server (it holds the key and the dumps) and not inside it or above it.
    /// Whether it exists and may be written is the folder's to say, at the time of use.
    /// </summary>
    public static string? CopyPathProblem(string? path, string backupDir, string dataDir)
    {
        if (string.IsNullOrWhiteSpace(path)) return null;
        if (!PathShapeOk(path)) return "copy_path";
        var full = Normal(path);
        // the folder of the dumps lies inside the data folder: it is asked first (its own code), then the data folder, which also covers a path above it
        if (full == Normal(backupDir) || Inside(full, Normal(backupDir))) return "copy_same";
        if (full == Normal(dataDir) || Inside(full, Normal(dataDir)) || Inside(Normal(dataDir), full)) return "copy_data";
        return null;
    }

    /// <summary>Whether two folders of a second target are the same folder (the stored form has no closing slash; a null or empty one is none).</summary>
    public static bool SamePath(string? a, string? b) =>
        !string.IsNullOrWhiteSpace(a) && !string.IsNullOrWhiteSpace(b) && Normal(a) == Normal(b);

    /// <summary>The form of a path of a second target: absolute, at most 300 characters, no control character, no <c>..</c>.</summary>
    public static bool PathShapeOk(string path) => path.Length is > 1 and <= 300 && !path.Any(char.IsControl) && path.StartsWith('/') && !path.Split('/').Contains("..");

    /// <summary>The full path without a closing slash; the root stays <c>/</c> (it must not become the empty text that lies inside nothing: <c>/.</c> is the root).</summary>
    private static string Normal(string path) { var full = Path.GetFullPath(path); return full.Length > 1 ? full.TrimEnd('/') : full; }

    /// <summary>Whether <paramref name="path"/> lies below <paramref name="folder"/>; the root folder holds everything but itself.</summary>
    private static bool Inside(string path, string folder) => folder == "/" ? path.Length > 1 && path[0] == '/' : folder.Length > 0 && path.StartsWith(folder + "/", StringComparison.Ordinal);
}

using System.Globalization;
using System.Text;

namespace JulOS.Backup;

/// <summary>
/// The pure rules of the backup: the names of the files, the checksum line, the time of the next run, the paths a second target may have, and whether the folder is a mount (docs/BACKUP.md). No file is opened here.
/// </summary>
public static class BackupRules
{
    public const string Prefix = "julos-db-", Suffix = ".sql.gz", HashSuffix = ".sha256", KeyName = "secret.key", WrappedName = "secret.key.wrapped";
    private const string Stamp = "yyyyMMdd'T'HHmmss'Z'";

    /// <summary>The name of the dump made at <paramref name="now"/>: <c>julos-db-20261207T030000Z.sql.gz</c> (UTC).</summary>
    public static string DumpName(DateTimeOffset now) => Prefix + now.UtcDateTime.ToString(Stamp, CultureInfo.InvariantCulture) + Suffix;

    /// <summary>The time a dump's name says, null for every other name (also <c>.tmp</c> and the checksum file).</summary>
    public static DateTimeOffset? ParseDumpTime(string fileName) =>
        fileName.StartsWith(Prefix, StringComparison.Ordinal) && fileName.EndsWith(Suffix, StringComparison.Ordinal) && fileName.Length > Prefix.Length + Suffix.Length
        && DateTimeOffset.TryParseExact(fileName[Prefix.Length..^Suffix.Length], Stamp, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var t) ? t : null;

    /// <summary>A leftover of a run that was cut off: one of OUR names with <c>.tmp</c> at the end (the dump or its checksum), nothing else.</summary>
    public static bool IsOurTemporary(string fileName) =>
        fileName.EndsWith(".tmp", StringComparison.Ordinal) && (ParseDumpTime(fileName[..^4]) is not null || (fileName.EndsWith(HashSuffix + ".tmp", StringComparison.Ordinal) && ParseDumpTime(fileName[..^(HashSuffix.Length + 4)]) is not null)
            || fileName == KeyName + ".tmp" || fileName == WrappedName + ".tmp");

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
    /// Why a path cannot be the second target, as a code (<c>backup.copy.*</c>), or null when it may be: absolute, no <c>..</c>, not the folder of the dumps, not the data folder of the server (it holds the key) and not inside the one or the other.
    /// Whether it exists and may be written is the folder's to say, at the time of use.
    /// </summary>
    public static string? CopyPathProblem(string? path, string backupDir, string dataDir)
    {
        if (string.IsNullOrWhiteSpace(path)) return null;
        if (!PathShapeOk(path)) return "copy_path";
        var full = Normal(path);
        if (full == Normal(backupDir) || Inside(full, Normal(backupDir)) || Inside(Normal(backupDir), full)) return "copy_same";
        if (full == Normal(dataDir) || Inside(full, Normal(dataDir)) || Inside(Normal(dataDir), full)) return "copy_data";
        return null;
    }

    /// <summary>The form of a path of a second target: absolute, at most 300 characters, no control character, no <c>..</c>.</summary>
    public static bool PathShapeOk(string path) => path.Length is > 1 and <= 300 && !path.Any(char.IsControl) && path.StartsWith('/') && !path.Split('/').Contains("..");

    private static string Normal(string path) => Path.GetFullPath(path).TrimEnd('/');

    private static bool Inside(string path, string folder) => folder.Length > 0 && path.StartsWith(folder + "/", StringComparison.Ordinal);

    /// <summary>Whether <paramref name="dir"/> is a mount point in the text of <c>/proc/self/mountinfo</c> (a folder of the host or a volume, not the layer of the container that is lost with it). The lines say the mount point in their fifth field, spaces as <c>\040</c>.</summary>
    public static bool IsMountPoint(IEnumerable<string> mountInfo, string dir)
    {
        var want = Normal(dir);
        foreach (var line in mountInfo)
        {
            var fields = line.Split(' ');
            if (fields.Length > 4 && fields[4].Replace("\\040", " ").TrimEnd('/') == want) return true;
        }
        return false;
    }
}

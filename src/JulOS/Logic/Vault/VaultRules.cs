using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace JulOS.Vault;

/// <summary>The pure rules of the vault: the shape of a key, the limits, the check of a value and of <c>If-Match</c>. No database (CODE-03).</summary>
public static partial class VaultRules
{
    public const int MaxValueBytes = 64 * 1024, MaxEntries = 500, MaxTotalBytes = 4 * 1024 * 1024;

    /// <summary>The door reads this much of a body (the value and a little slack, so a value just over the limit is told <c>too_large</c> and not cut off).</summary>
    public const int BodyCap = MaxValueBytes + 1024;

    [GeneratedRegex("^[a-z0-9][a-z0-9._-]{0,99}$")]
    private static partial Regex KeyShape();

    public static bool IsKey(string? key) => key is not null && KeyShape().IsMatch(key);

    /// <summary>The version the caller says it saw: 0 (create) or a positive number; null when it is not a number or negative.</summary>
    public static int? ParseVersion(string? ifMatch) => int.TryParse(ifMatch?.Trim().Trim('"'), System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out var v) ? v : null;

    /// <summary>True when the bytes are UTF-8 text holding exactly one JSON value. The text is kept as sent.</summary>
    public static bool TryJson(byte[] body, out string text)
    {
        text = "";
        try
        {
            text = new UTF8Encoding(false, true).GetString(body);
            if (text.StartsWith('\uFEFF')) return false;   // a byte order mark would be written back inside the answer's JSON
            using var doc = JsonDocument.Parse(body);
            return true;
        }
        catch (Exception e) when (e is JsonException or ArgumentException) { return false; }
    }

    /// <summary>Whether the app and person may hold one more entry of this size: <paramref name="count"/> and <paramref name="total"/> are what they hold now WITHOUT the entry that is replaced.</summary>
    public static bool Fits(int count, long total, int size) => count < MaxEntries && total + size <= MaxTotalBytes;
}

namespace JulOS.Links;

/// <summary>
/// What base an app must have to be linked to JulOS (decision 125): <see cref="Min"/>, the first base that re-links by <c>install.json</c>. A pure SemVer 2.0 compare (the pre-release order of the spec: <c>2.0.1-dev.9 &lt; 2.0.1-dev.38 &lt; 2.0.1</c>; build metadata after <c>+</c> is ignored) and
/// the one rule <see cref="TooOld"/> that the store's Connect and the grant exchange share (C-14). No database, no network.
/// </summary>
public static class BaseVersions
{
    public const string Min = LinkRules.MinBaseVersion;

    /// <summary>What an about said of its base: nothing could be read (a null <c>Seen</c>), it has no version field (<see cref="Seen.Absent"/>), or a field with its text (null text: not a string).</summary>
    public sealed record Seen(bool Present, string? Value)
    {
        public static readonly Seen Absent = new(false, null);
    }

    /// <summary>
    /// Whether the app is too old. <paramref name="seen"/> null: the about could not be read at all (a fresh install has not started yet), never too old. No version field: never too old (an app of another make is not judged by a word it does not say). A field that is not a version
    /// that parses counts as too old.
    /// </summary>
    public static bool TooOld(Seen? seen) =>
        seen is { Present: true } && (seen.Value is null || Compare(seen.Value, Min) is not { } c || c < 0);

    /// <summary>The order of two versions: negative, zero or positive; null when either is not a SemVer 2.0 version.</summary>
    public static int? Compare(string? a, string? b) => Parse(a) is { } x && Parse(b) is { } y ? Order(x, y) : null;

    private sealed record V(ulong[] Core, string[] Pre);

    private static V? Parse(string? s)
    {
        if (string.IsNullOrEmpty(s) || s.Length > 64) return null;
        var plus = s.IndexOf('+');
        if (plus >= 0)
        {
            if (plus == s.Length - 1 || !s[(plus + 1)..].Split('.').All(id => id.Length > 0 && id.All(IsIdChar))) return null;
            s = s[..plus];
        }
        var dash = s.IndexOf('-');
        var core = (dash >= 0 ? s[..dash] : s).Split('.');
        if (core.Length != 3 || !core.All(p => Numeric(p) && ulong.TryParse(p, out _))) return null;
        string[] pre = [];
        if (dash >= 0)
        {
            pre = s[(dash + 1)..].Split('.');
            if (pre.Any(id => id.Length == 0 || !id.All(IsIdChar) || (id.All(char.IsAsciiDigit) && !(Numeric(id) && ulong.TryParse(id, out _))))) return null;
        }
        return new V([.. core.Select(ulong.Parse)], pre);
    }

    private static bool IsIdChar(char c) => char.IsAsciiLetterOrDigit(c) || c == '-';

    /// <summary>Digits only, no leading zero (but 0 itself).</summary>
    private static bool Numeric(string p) => p.Length > 0 && p.All(char.IsAsciiDigit) && (p.Length == 1 || p[0] != '0');

    private static int Order(V a, V b)
    {
        for (var i = 0; i < 3; i++) if (a.Core[i] != b.Core[i]) return a.Core[i].CompareTo(b.Core[i]);
        if (a.Pre.Length == 0 || b.Pre.Length == 0) return b.Pre.Length.CompareTo(a.Pre.Length);          // a release is above its own pre-releases
        for (var i = 0; i < Math.Min(a.Pre.Length, b.Pre.Length); i++)
        {
            var (x, y) = (a.Pre[i], b.Pre[i]);
            var (nx, ny) = (x.All(char.IsAsciiDigit), y.All(char.IsAsciiDigit));
            var c = nx && ny ? ulong.Parse(x).CompareTo(ulong.Parse(y)) : nx ? -1 : ny ? 1 : string.CompareOrdinal(x, y);          // numbers below words, words by ASCII
            if (c != 0) return Math.Sign(c);
        }
        return a.Pre.Length.CompareTo(b.Pre.Length);
    }
}

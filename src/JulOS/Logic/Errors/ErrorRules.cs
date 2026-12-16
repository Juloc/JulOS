using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace JulOS.Errors;

/// <summary>
/// The pure rules of an error report (decision 132): what the door accepts. Strict on purpose: a report that is wrong in ANY field is dropped alone (the others of the call are kept). Nothing is repaired except one thing: a time in the future is taken as now, so a clock that runs ahead cannot
/// place a group where the retention never reaches it. No database, no network.
/// </summary>
public static partial class ErrorRules
{
    public const int MaxFrames = 20, MaxFrame = 300, MaxPath = 200, MaxText = 200, MaxVersion = 50, MaxCount = 1_000_000;

    public static readonly string[] Kinds = ["exception", "status"];

    // \z, not $ (which also matches before a final line feed), and [0-9], not \d (which takes the digits of other scripts)
    [GeneratedRegex(@"^[A-Za-z0-9_.`<>+,\[\]-]+:[0-9]+\z", RegexOptions.CultureInvariant)] private static partial Regex FrameShape();
    [GeneratedRegex(@"^[0-9a-f]{16}\z", RegexOptions.CultureInvariant)] private static partial Regex FingerprintShape();

    public static bool FingerprintOk(string? s) => s is not null && FingerprintShape().IsMatch(s);

    public static bool FrameOk(string? s) => s is { Length: > 0 and <= MaxFrame } && FrameShape().IsMatch(s);

    private static bool Plain(string s, int max) => s.Length > 0 && s.Length <= max && !s.Any(char.IsControl);

    private static bool Text(JsonElement o, string name, out string? value)
    {
        value = null;
        if (!o.TryGetProperty(name, out var v) || v.ValueKind == JsonValueKind.Null) return true;
        if (v.ValueKind != JsonValueKind.String) return false;
        value = v.GetString();
        return true;
    }

    private static bool Time(JsonElement o, string name, DateTimeOffset now, out DateTimeOffset value)
    {
        value = default;
        if (!o.TryGetProperty(name, out var v) || v.ValueKind != JsonValueKind.String || v.GetString() is not { Length: > 0 and <= 40 } s) return false;
        if (!DateTimeOffset.TryParse(s, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out value)) return false;
        if (value > now) value = now;
        return true;
    }

    /// <summary>The report as the door accepts it, or null when any field is wrong or missing (unknown fields are ignored, so a newer app's report still comes in).</summary>
    public static ErrorReport? Read(JsonElement o, DateTimeOffset now)
    {
        // a text with a lone surrogate (an escape such as \ud800) cannot be read as text: that report is wrong like any other
        try { return ReadFields(o, now); }
        catch (InvalidOperationException) { return null; }
    }

    private static ErrorReport? ReadFields(JsonElement o, DateTimeOffset now)
    {
        if (o.ValueKind != JsonValueKind.Object) return null;
        if (!Text(o, "kind", out var kind) || kind is null || !Kinds.Contains(kind)) return null;
        if (!Text(o, "type", out var type) || type is null || !Plain(type, MaxText)) return null;
        if (!Text(o, "fingerprint", out var fingerprint) || !FingerprintOk(fingerprint)) return null;
        if (!Text(o, "path", out var path) || path is not null && (!Plain(path, MaxPath) || path[0] != '/')) return null;
        if (!Text(o, "source", out var source) || source is not null && !Plain(source, MaxText)) return null;
        if (!Text(o, "appVersion", out var appVersion) || appVersion is null || !Plain(appVersion, MaxVersion)) return null;
        if (!Text(o, "baseVersion", out var baseVersion) || baseVersion is null || !Plain(baseVersion, MaxVersion)) return null;

        int? status = null;
        if (o.TryGetProperty("status", out var st) && st.ValueKind != JsonValueKind.Null)
        {
            if (st.ValueKind != JsonValueKind.Number || !st.TryGetInt32(out var code) || code is < 100 or > 599) return null;
            status = code;
        }

        if (!o.TryGetProperty("count", out var n) || n.ValueKind != JsonValueKind.Number || !n.TryGetInt64(out var count) || count is < 1 or > MaxCount) return null;

        if (!o.TryGetProperty("frames", out var list) || list.ValueKind != JsonValueKind.Array || list.GetArrayLength() > MaxFrames) return null;
        var frames = new List<string>(list.GetArrayLength());
        foreach (var f in list.EnumerateArray())
        {
            if (f.ValueKind != JsonValueKind.String || f.GetString() is not { } frame || !FrameOk(frame)) return null;
            frames.Add(frame);
        }

        if (!Time(o, "firstTime", now, out var first) || !Time(o, "time", now, out var time)) return null;
        if (first > time) first = time;
        return new ErrorReport(kind, type, fingerprint!, frames, path, status, source, appVersion, baseVersion, first, time, count);
    }

    /// <summary>
    /// The reports of one call that are kept, and how many were dropped: the first <see cref="ErrorPaths.MaxReports"/> are looked at, each wrong one is dropped alone, the ones past the limit are dropped and counted. Two reports of one group in one call are one (the counts add, the earliest
    /// first time and the latest time stand, the later report gives the rest).
    /// </summary>
    public static (IReadOnlyList<ErrorReport> Kept, int Taken, int Dropped) ReadAll(IReadOnlyList<JsonElement> reports, DateTimeOffset now)
    {
        var groups = new Dictionary<string, ErrorReport>(StringComparer.Ordinal);
        var taken = 0;
        foreach (var raw in reports.Take(ErrorPaths.MaxReports))
        {
            if (Read(raw, now) is not { } r) continue;
            taken++;
            groups[r.Fingerprint] = groups.TryGetValue(r.Fingerprint, out var before)
                ? (r.Time >= before.Time ? r : before) with { Count = before.Count + r.Count, FirstTime = before.FirstTime < r.FirstTime ? before.FirstTime : r.FirstTime, Time = before.Time > r.Time ? before.Time : r.Time }
                : r;
        }
        return ([.. groups.Values], taken, reports.Count - taken);
    }
}

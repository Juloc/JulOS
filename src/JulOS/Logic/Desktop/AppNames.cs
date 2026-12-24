using Base.Ui;

namespace JulOS.Desktop;

/// <summary>
/// The names on a person's desk, pure. A name stored with the app's own address behind it (the centre's names are unique) is shown without it; the address comes back only where THIS person sees two tiles of the same name. Decided at showing, nothing stored changes, and a name
/// never says which app something is.
/// </summary>
public static class AppNames
{
    public static string Plain(string name, string address)
    {
        if (Host(address) is not { } host) return name;
        var tail = " (" + host + ")";
        return name.Length > tail.Length && name.EndsWith(tail, StringComparison.OrdinalIgnoreCase) ? name[..^tail.Length].TrimEnd() : name;
    }

    /// <summary>The entries with the names to show; <c>Address</c> is the connected app's, null for a place of JulOS (it never gets one).</summary>
    public static IReadOnlyList<AppEntry> Shown(IReadOnlyList<(AppEntry Entry, string? Address)> tiles)
    {
        var plain = tiles.Select(t => t.Address is null ? t.Entry.Name : Plain(t.Entry.Name, t.Address)).ToList();
        var twice = plain.GroupBy(n => n, StringComparer.OrdinalIgnoreCase).Where(g => g.Count() > 1).Select(g => g.Key).ToHashSet(StringComparer.OrdinalIgnoreCase);
        return [.. tiles.Select((t, i) =>
        {
            var name = t.Address is not null && twice.Contains(plain[i]) && Host(t.Address) is { } host ? $"{plain[i]} ({host})" : plain[i];
            return name == t.Entry.Name ? t.Entry : t.Entry with { Name = name };
        })];
    }

    private static string? Host(string address) => Uri.TryCreate(address, UriKind.Absolute, out var u) && u.Authority.Length > 0 ? u.Authority : null;
}

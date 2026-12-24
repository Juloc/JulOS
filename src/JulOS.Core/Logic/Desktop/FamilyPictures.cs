namespace JulOS.Desktop;

/// <summary>
/// The family's 3D picture of a known app (base decision 843): the base serves one set at /base/app-icons, so a family app shows its 3D picture on the
/// desk and in the store even while it still runs an older base that serves an older icon itself. The name is found from the store id or from the first
/// label of the app's address (nas.example.com: "nas"), with the few names that differ from the set's; none for an app the set does not know (its own icon stays).
/// </summary>
public static class FamilyPictures
{
    private static readonly Dictionary<string, string> Alias = new(StringComparer.OrdinalIgnoreCase)
    {
        ["todo"] = "to-do", ["school-notes"] = "school", ["web"] = "finance", ["fullworth"] = "finance", ["os"] = "julos", ["rechner"] = "hosts", ["machines"] = "hosts", ["docker-app"] = "docker",
    };

    /// <summary>The picture's address on this server, or none.</summary>
    public static string? For(string? storeId, string? address)
    {
        foreach (var name in Candidates(storeId, address))
            if (Base.Web.FamilyIcons.Path(Alias.TryGetValue(name, out var a) ? a : name) is { } path) return path;
        return null;
    }

    private static IEnumerable<string> Candidates(string? storeId, string? address)
    {
        if (!string.IsNullOrWhiteSpace(storeId)) yield return storeId.Trim().ToLowerInvariant();
        if (Uri.TryCreate(address, UriKind.Absolute, out var uri) && uri.Host.Split('.') is { Length: > 1 } labels) yield return labels[0].ToLowerInvariant();
    }
}

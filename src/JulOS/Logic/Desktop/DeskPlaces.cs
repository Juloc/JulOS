using Base.Core;
using Base.Service;
using Base.Ui;

namespace JulOS.Desktop;

/// <summary>A place of JulOS itself that has a tile on the desk: a path of this server. <see cref="OwnerOnly"/> places are shown to the owner of the centre alone (the page still checks the owner again); <see cref="NeedsRole"/> places to the owner and to a person who has a role in some app (the page still decides who may do the thing).</summary>
public sealed record DeskPlace(string Id, Localized Name, string Href, string Keywords = "", bool OwnerOnly = false, string Symbol = "grid", bool NeedsRole = false, string? Picture = null);

/// <summary>JulOS's own places on the desk. Each has its own symbol of the base's icon set, drawn as a themed icon (the base's decision 468, KIT-04).</summary>
public static class DeskPlaces
{
    /// <summary>The address a window of a connected app comes back at: the one it was left at while it lies at the very origin JulOS holds for that app (a session of a remote computer, not the list again), else the app's own start (SEC-02).</summary>
    public static string Back(string start, string? left) =>
        left is { Length: > 0 and <= 500 } && Uri.TryCreate(start, UriKind.Absolute, out var own) && Uri.TryCreate(left, UriKind.Absolute, out var at)
        && (own.Scheme == Uri.UriSchemeHttps || own.Scheme == Uri.UriSchemeHttp) && at.UserInfo.Length == 0 && at.Scheme == own.Scheme && at.IdnHost == own.IdnHost && at.Port == own.Port ? at.AbsoluteUri : start;

    public const string IconHref = "/icon.svg";

    public static IReadOnlyList<DeskPlace> All { get; } =
    [
        new("julos.approvals", new Localized("AI approvals", "KI-Freigaben"), "/approvals", "ai tools yes", Symbol: "key", Picture: "approvals"),
        new("julos.hosts", new Localized("Machines", "Rechner"), "/hosts", "computers agent remote pair", Symbol: "monitor", Picture: "hosts"),
        new("julos.store", new Localized("Store", "Store"), "/store", "install apps", OwnerOnly: true, Symbol: "bag", Picture: "store"),
        new("julos.centre", new Localized("Sign-in centre", "Anmelde-Zentrale"), "/centre", "sign in people roles", OwnerOnly: true, Symbol: "shield", Picture: "centre"),
        new("julos.people", new Localized("People", "Personen"), "/persons", "people accounts invite roles", OwnerOnly: true, Symbol: "user", Picture: "people"),
        new("julos.settings", new Localized("Settings", "Einstellungen"), "/settings", "appearance language colour", Symbol: "sliders", Picture: "settings"),
    ];

    /// <summary>JulOS's own entry with the picture of the tile a window's path belongs to (the longest that fits), so a window that comes back with the page looks as it did when the tile opened it; no tile: the entry as it is.</summary>
    public static AppEntry PictureOf(AppEntry julos, IReadOnlyList<AppEntry> apps, string href)
    {
        var path = href.Split('?', '#')[0];
        var tile = apps.Where(a => a.Href.StartsWith('/') && a.Href.Length > 1 && (path == a.Href || path.StartsWith(a.Href.TrimEnd('/') + "/", StringComparison.Ordinal))).MaxBy(a => a.Href.Length);
        return tile is null ? julos : julos with { ImageHref = tile.ImageHref, Symbol = tile.Symbol };
    }

    /// <summary>Whether <paramref name="href"/> is a path of one of JulOS's own places the person has a tile for (<paramref name="tiles"/> is the list the page shows): the path of a tile or one below it on a path boundary ("/store" and "/store/settings", not "/storex"). A query or a fragment ends the path. Pure.</summary>
    public static bool IsOwnPlace(IEnumerable<AppEntry> tiles, string? href)
    {
        if (!RequestChecks.IsLocalPath(href)) return false;
        var path = href!;
        var end = path.AsSpan().IndexOfAny('?', '#');
        if (end >= 0) path = path[..end];
        foreach (var place in All)
        {
            if (!tiles.Any(t => t.Id == place.Id)) continue;
            if (path == place.Href || path.StartsWith(place.Href + "/", StringComparison.Ordinal)) return true;
        }
        return false;
    }
}

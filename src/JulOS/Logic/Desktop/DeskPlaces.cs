using Base.Core;
using Base.Service;
using Base.Ui;

namespace JulOS.Desktop;

/// <summary>A place of JulOS itself that has a tile on the desk: a path of this server. <see cref="OwnerOnly"/> places are shown to the owner of the centre alone (the page still checks the owner again); <see cref="NeedsRole"/> places to the owner and to a person who has a role in some app (the page still decides who may do the thing).</summary>
public sealed record DeskPlace(string Id, Localized Name, string Href, string Keywords = "", bool OwnerOnly = false, string Symbol = "grid", bool NeedsRole = false, string? Picture = null);

/// <summary>JulOS's own places on the desk. Each has its own symbol of the base's icon set, drawn as a themed icon (the base's decision 468, KIT-04).</summary>
public static class DeskPlaces
{
    public const string IconHref = "/icon.svg";

    public static IReadOnlyList<DeskPlace> All { get; } =
    [
        new("julos.approvals", new Localized("AI approvals", "KI-Freigaben"), "/approvals", "ai tools yes", Symbol: "key", Picture: "approvals"),
        new("julos.hosts", new Localized("Machines", "Rechner"), "/hosts", "computers agent remote pair", Symbol: "monitor", Picture: "hosts"),
        new("julos.store", new Localized("Store", "Store"), "/store", "install apps", OwnerOnly: true, Symbol: "bag", Picture: "store"),
        new("julos.centre", new Localized("Sign-in centre", "Anmelde-Zentrale"), "/centre", "sign in people roles", OwnerOnly: true, Symbol: "shield", Picture: "centre"),
        new("julos.people", new Localized("People", "Personen"), "/people", "people accounts invite roles", OwnerOnly: true, Symbol: "user", Picture: "people"),
        new("julos.settings", new Localized("Settings", "Einstellungen"), "/settings", "appearance language colour", Symbol: "sliders", Picture: "settings"),
        new("julos.invite", new Localized("Invite a person", "Person einladen"), "/invite", "invite person link access", Symbol: "plus", NeedsRole: true, Picture: "invite"),
    ];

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

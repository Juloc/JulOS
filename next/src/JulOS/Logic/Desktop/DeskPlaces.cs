using Base.Core;

namespace JulOS.Desktop;

/// <summary>A place of JulOS itself that has a tile on the desk: a path of this server. <see cref="OwnerOnly"/> places are shown to the owner of the centre alone (the page still checks the owner again).</summary>
public sealed record DeskPlace(string Id, Localized Name, string Href, string Keywords = "", bool OwnerOnly = false);

/// <summary>JulOS's own places on the desk. The icon of every tile is the icon of JulOS (a path of this server, KIT-04) until the base can draw a letter or a glyph for an app (docs/DECISIONS.md 61).</summary>
public static class DeskPlaces
{
    public const string IconHref = "/icon.svg";

    public static IReadOnlyList<DeskPlace> All { get; } =
    [
        new("julos.apps", new Localized("My apps", "Meine Apps"), "/apps", "invite requests access"),
        new("julos.hosts", new Localized("Machines", "Rechner"), "/hosts", "agent computer host"),
        new("julos.approvals", new Localized("AI approvals", "KI-Freigaben"), "/approvals", "ai tools yes"),
        new("julos.store", new Localized("Store", "Store"), "/store", "install apps", OwnerOnly: true),
        new("julos.centre", new Localized("Sign-in centre", "Anmelde-Zentrale"), "/centre", "sign in people roles", OwnerOnly: true),
        new("julos.settings", new Localized("Settings", "Einstellungen"), "/settings", "appearance language colour"),
    ];
}

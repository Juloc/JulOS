using Base.Core;

namespace JulOS.Desktop;

/// <summary>A place of JulOS itself that has a tile on the desk: a path of this server. <see cref="OwnerOnly"/> places are shown to the owner of the centre alone (the page still checks the owner again).</summary>
public sealed record DeskPlace(string Id, Localized Name, string Href, string Keywords = "", bool OwnerOnly = false, string Symbol = "grid");

/// <summary>JulOS's own places on the desk. Each has its own symbol of the base's icon set, drawn as a themed icon (the base's decision 468, KIT-04).</summary>
public static class DeskPlaces
{
    public const string IconHref = "/icon.svg";

    public static IReadOnlyList<DeskPlace> All { get; } =
    [
        new("julos.apps", new Localized("My apps", "Meine Apps"), "/apps", "invite requests access", Symbol: "grid"),
        new("julos.approvals", new Localized("AI approvals", "KI-Freigaben"), "/approvals", "ai tools yes", Symbol: "key"),
        new("julos.hosts", new Localized("Machines", "Rechner"), "/hosts", "computers agent remote pair", Symbol: "monitor"),
        new("julos.store", new Localized("Store", "Store"), "/store", "install apps", OwnerOnly: true, Symbol: "bag"),
        new("julos.centre", new Localized("Sign-in centre", "Anmelde-Zentrale"), "/centre", "sign in people roles", OwnerOnly: true, Symbol: "shield"),
        new("julos.settings", new Localized("Settings", "Einstellungen"), "/settings", "appearance language colour", Symbol: "sliders"),
    ];
}

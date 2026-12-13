using Base.Core;

namespace JulOS.Desktop;

/// <summary>A place of JulOS itself that has a tile on the desk: a path of this server. <see cref="OwnerOnly"/> places are shown to the owner of the centre alone (the page still checks the owner again); <see cref="NeedsRole"/> places to the owner and to a person who has a role in some app (the page still decides who may do the thing).</summary>
public sealed record DeskPlace(string Id, Localized Name, string Href, string Keywords = "", bool OwnerOnly = false, string Symbol = "grid", bool NeedsRole = false);

/// <summary>JulOS's own places on the desk. Each has its own symbol of the base's icon set, drawn as a themed icon (the base's decision 468, KIT-04).</summary>
public static class DeskPlaces
{
    public const string IconHref = "/icon.svg";

    public static IReadOnlyList<DeskPlace> All { get; } =
    [
        new("julos.invite", new Localized("Invite a person", "Person einladen"), "/invite", "invite person link access", Symbol: "plus", NeedsRole: true),
        new("julos.approvals", new Localized("AI approvals", "KI-Freigaben"), "/approvals", "ai tools yes", Symbol: "key"),
        new("julos.hosts", new Localized("Machines", "Rechner"), "/hosts", "computers agent remote pair", Symbol: "monitor"),
        new("julos.store", new Localized("Store", "Store"), "/store", "install apps", OwnerOnly: true, Symbol: "bag"),
        new("julos.centre", new Localized("Sign-in centre", "Anmelde-Zentrale"), "/centre", "sign in people roles", OwnerOnly: true, Symbol: "shield"),
        new("julos.people", new Localized("People", "Personen"), "/people", "people accounts invite roles", OwnerOnly: true, Symbol: "user"),
        new("julos.settings", new Localized("Settings", "Einstellungen"), "/settings", "appearance language colour", Symbol: "sliders"),
    ];
}

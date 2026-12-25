using Base.Ui;
using Base.Web.Desk;
using JulOS.Store;

namespace JulOS.Desktop;

/// <summary>
/// The tiles of a person from what the desk holds in memory, pure. The connected machines app stands in the place of JulOS's own tile <see cref="MachinesPlace"/> and KEEPS that id, so stored pins and places of the built-in tile lead to the app without being rewritten, and lead to the
/// built-in place again when the app is gone. The app is recognised by the id kept with its link alone, never by its name or by what it says of itself.
/// </summary>
public static class DeskTiles
{
    public const string MachinesPlace = "julos.hosts";

    public static bool IsMachines(string? linkId) => linkId is "rechner" or "machines";

    private static bool Has(DeskSnapshot snap, Guid person, DeskApp app) => snap.Owner == person || snap.Members.TryGetValue(person, out var mine) && mine.Contains(app.Id);

    /// <summary>The machines app the person has a tile for, else null. Somebody without a role in it learns nothing of it.</summary>
    public static DeskApp? MachinesApp(DeskSnapshot snap, Guid person) => snap.Apps.FirstOrDefault(a => IsMachines(a.LinkId) && Has(snap, person, a));

    /// <summary>The store entry's name in the person's language, matched by the app id of the link; null when there is none.</summary>
    public static string? StoreName(IReadOnlyDictionary<string, AppSummary>? names, string? appId, string language) =>
        appId is not null && names is not null && names.TryGetValue(appId, out var n) ? language == "de" ? n.De : n.En : null;

    /// <summary>The names of one entry of the docker app: its own, and for a language it has none for the name of the ONE desk app with that link id; two of them say nothing.</summary>
    public static AppSummary? NamesOf(AppSummary? entry, IReadOnlyList<DeskApp> apps, string appId)
    {
        if (entry is { De: not null, En: not null }) return entry;
        var linked = apps.Where(a => a.LinkId == appId).Take(2).ToList();
        return linked.Count == 1 && AppNames.Plain(linked[0].Name, linked[0].Href) is { Length: > 0 } own ? new AppSummary(entry?.De ?? own, entry?.En ?? own) : entry;
    }

    public static IReadOnlyList<AppEntry> For(DeskSnapshot snap, Guid person, string lang, IReadOnlySet<string> storePictures, IReadOnlyDictionary<string, AppSummary>? names = null)
    {
        var owner = snap.Owner == person;
        var member = snap.Members.ContainsKey(person);
        var machines = MachinesApp(snap, person);
        var list = new List<(AppEntry Entry, string? Address)>();
        foreach (var place in DeskPlaces.All)
        {
            if (place.OwnerOnly && !owner || place.NeedsRole && !owner && !member) continue;
            var picture = place.Picture is null ? null : Base.Web.FamilyIcons.Path(place.Picture);   // the 3D picture of the owner's set where one exists (base decision 838)
            list.Add(place.Id == MachinesPlace && machines is not null
                ? (new AppEntry(place.Id, place.Name.For(lang), picture ?? DeskPlaces.IconHref, machines.Href, place.Keywords, Symbol: place.Symbol, ImageHref: picture), machines.Href)
                : (new AppEntry(place.Id, place.Name.For(lang), DeskPlaces.IconHref, place.Href, place.Keywords, Symbol: place.Symbol, ImageHref: picture), null));
        }
        foreach (var app in snap.Apps)
        {
            if (app.Id == machines?.Id || !Has(snap, person, app)) continue;
            var id = app.Id.ToString("D");
            // the family's picture by id or address, else for the owner the store's own picture of the app, else the app's real icon through the base's icon door (its decision 414)
            var picture = FamilyPictures.For(app.Slug, app.Href) ?? (owner && app.Slug is { } slug && storePictures.Contains(slug) ? StoreRules.MediaPath(slug) : null);
            list.Add((new AppEntry(id, StoreName(names, app.LinkId, lang) ?? app.Name, picture ?? DeskPaths.Icon(id), app.Href, ImageHref: picture), app.Href));
        }
        return AppNames.Shown(list);
    }
}

using Base.Ui;
using Base.Web.Desk;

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

    public static IReadOnlyList<AppEntry> For(DeskSnapshot snap, Guid person, string lang)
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
            list.Add((new AppEntry(id, app.Name, DeskPaths.Icon(id), app.Href, ImageHref: FamilyPictures.For(null, app.Href)), app.Href));          // the app's real icon through the base's icon door (the base's decision 414)
        }
        return [.. list.Select(t => t.Entry)];
    }
}

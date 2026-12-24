using Base.Ui;

namespace JulOS.Desktop;

/// <summary>
/// Pins and places a person stored under the machines app's own id, read as the one machines tile (<see cref="DeskTiles.MachinesPlace"/>), without a double where both are stored. Pure and only for showing: the database is not written here.
/// </summary>
public static class DeskRedirect
{
    public static DeskState Apply(DeskState desk, Guid? machinesApp)
    {
        if (machinesApp is not { } guid) return desk;
        var from = guid.ToString("D");
        string To(string id) => id == from ? DeskTiles.MachinesPlace : id;
        List<string> Ids(IEnumerable<string> ids) => [.. ids.Select(To).Distinct(StringComparer.Ordinal)];
        var taken = new HashSet<string>(StringComparer.Ordinal);
        var folders = desk.Folders.Select(f => f with { Apps = [.. f.Apps.Select(To).Where(a => a != DeskTiles.MachinesPlace || taken.Add(a))] }).ToList();
        return desk with
        {
            Pinned = Ids(desk.Pinned),
            Favourites = Ids(desk.Favourites),
            Known = desk.Known is { } known ? Ids(known) : null,
            Folders = folders,
            Widgets = [.. desk.Widgets.Select(w => w with { App = To(w.App) }).DistinctBy(w => (w.App, w.Widget))],
            Icons = desk.Icons is { } icons ? [.. icons.Select(i => i with { App = To(i.App) }).DistinctBy(i => i.Key)] : desk.Icons,
            Machines = desk.Machines is { } machines ? [.. machines.Select(m => m with { App = To(m.App) }).Distinct()] : desk.Machines,
            Windows = [.. desk.Windows.Select(w => w with { App = To(w.App) }).Reverse().DistinctBy(w => w.App == "julos" ? w.App + " " + w.Href : w.App).Reverse()],
        };
    }

    /// <summary>Whether a change of the desk takes the machines tile away: the same must then be done to what is stored under the app's own id.</summary>
    public static bool TakesAway(string kind, string? value, string? name, bool on) =>
        value == DeskTiles.MachinesPlace && (kind is "pin" or "favourite" or "widget" && !on || kind == "home" && name == "off-home");
}

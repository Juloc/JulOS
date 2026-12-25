using JulOS.Desktop;
using JulOS.Store;

namespace JulOS.Tests.Desktop;

/// <summary>One name for an app on every page: the store entry's, else the one the desk already shows.</summary>
public sealed class EntryNamesTests
{
    private static DeskApp App(string name, string? link, string href = "https://calendar.example.com/") => new(Guid.NewGuid(), name, href, link);

    [Fact]
    public void An_entry_without_names_takes_the_one_of_the_desk() =>
        Assert.Equal(new AppSummary("Kalender", "Kalender"), DeskTiles.NamesOf(null, [App("Kalender", "calendar"), App("Dateien", "files")], "calendar"));

    [Fact]
    public void The_address_behind_the_name_is_not_said() =>
        Assert.Equal("Kalender", DeskTiles.NamesOf(null, [App("Kalender (calendar.example.com)", "calendar")], "calendar")!.De);

    [Fact]
    public void The_entry_s_own_names_win_and_only_the_missing_language_is_filled()
    {
        var own = new AppSummary("Kalender", "Calendar");
        Assert.Same(own, DeskTiles.NamesOf(own, [App("Termine", "calendar")], "calendar"));
        Assert.Equal(new AppSummary("Termine", "Calendar"), DeskTiles.NamesOf(new AppSummary(null, "Calendar"), [App("Termine", "calendar")], "calendar"));
    }

    [Fact]
    public void Two_apps_of_one_id_or_none_say_nothing()
    {
        Assert.Null(DeskTiles.NamesOf(null, [App("Kalender", "calendar"), App("Zweiter", "calendar")], "calendar"));
        Assert.Null(DeskTiles.NamesOf(null, [App("calendar", null)], "calendar"));          // never a guess from the name
    }
}

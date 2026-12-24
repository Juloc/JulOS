using Base.Service;
using Base.Ui;

namespace JulOS.Start;

/// <summary>The settings of JulOS: the base's one settings page inside the app's menu (UI-12), the areas as sections, personal first (appearance, account, AI), then administration (the backup of the owner, the installation, connections). Any signed-in person may open it; the areas check their own permission.</summary>
[Page("/settings", Permissions.Session, MaxBody = 4096)]
public sealed class SettingsPage(JulOS.Desktop.DeskMemory memory) : Page
{
    private bool _machines;

    public override ValueTask Load(PageContext c)
    {
        _machines = memory.MachinesAppFor(c.Caller!.UserId) is not null;
        return ValueTask.CompletedTask;
    }

    public override void Define(PageBody page)
    {
        page.Title("settings.title");
        page.Add(new SettingsAreas());
        // the menu shows the connected machines app instead of this place: adding and pairing stay reachable from here
        if (_machines) page.Add(new Card("nav.hosts", new RowList(new ListRow(new Lead("monitor"), new T("nav.hosts"), null) { Href = "/hosts" })));
    }
}

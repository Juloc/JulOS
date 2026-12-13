using Base.Service;
using Base.Ui;

namespace JulOS.Start;

/// <summary>The settings of JulOS: the base's one settings page inside the app's menu (UI-12), the areas as sections, personal first (appearance, account, AI), then administration (the backup of the owner, the installation, connections). Any signed-in person may open it; the areas check their own permission.</summary>
[Page("/settings", Permissions.Session, MaxBody = 4096)]
public sealed class SettingsPage : Page
{
    public override ValueTask Load(PageContext c) => ValueTask.CompletedTask;

    public override void Define(PageBody page)
    {
        page.Title("settings.title");
        page.Add(new SettingsAreas());
    }
}

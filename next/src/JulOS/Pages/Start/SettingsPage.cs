using Base.Service;
using Base.Ui;
using Base.Web.Pages;
using JulOS.Hub;

namespace JulOS.Start;

/// <summary>The settings of JulOS for now: the base's appearance card (light or dark, own colour, language) and, for the owner's role, the way to the backup. Any signed-in person may change their own settings. The account, devices, people and installation are pages of the base.</summary>
[Page("/settings", Permissions.Session, MaxBody = 4096)]
public sealed class SettingsPage : Page
{
    private Caller _caller = null!;
    private bool _centre;

    public override ValueTask Load(PageContext c)
    {
        _caller = c.Caller!;
        _centre = c.Allows(HubPermissions.Centre);          // the page of the backup is the owner's; the menu of the owner shows this link, the page itself says 403 to another administrator
        return ValueTask.CompletedTask;
    }

    public override void Define(PageBody page)
    {
        page.Title("settings.title").Layout("columns");
        page.Add(AppearanceCard.For(_caller, Form, "/settings"));
        if (_centre) page.Add(new Card("settings.backup", new Muted("settings.backup_text"), new El(Tag.Div, new LinkButton("/settings/backup", "settings.backup", ButtonKind.Outline) { IconName = Ic.Shield }).Class("cluster")));
    }
}

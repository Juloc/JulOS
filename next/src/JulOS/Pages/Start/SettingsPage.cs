using Base.Service;
using Base.Ui;
using Base.Web.Pages;

namespace JulOS.Start;

/// <summary>The settings of JulOS for now: the base's appearance card (light or dark, own colour, language). Any signed-in person may change their own settings. The account, devices, people and installation are pages of the base.</summary>
[Page("/settings", Permissions.Session, MaxBody = 4096)]
public sealed class SettingsPage : Page
{
    private Caller _caller = null!;

    public override ValueTask Load(PageContext c)
    {
        _caller = c.Caller!;
        return ValueTask.CompletedTask;
    }

    public override void Define(PageBody page)
    {
        page.Title("settings.title").Layout("columns");
        page.Add(AppearanceCard.For(_caller, Form, "/settings"));
    }
}

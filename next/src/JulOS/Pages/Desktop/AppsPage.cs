using Base.Service;
using Base.Ui;
using JulOS.Access;

namespace JulOS.Desktop;

/// <summary>
/// "My apps" at <c>/apps</c>, what the start page showed before the desktop took <c>/</c> (decision 62): for any signed-in person, the apps they have a role in and the requests of theirs that wait (decision 28: a person sees only the apps they have a role in), a link to invite somebody when
/// they may. An ordinary server page with the menu around it, so nothing the desktop does not show is lost. One service call.
/// </summary>
[Page("/apps", Permissions.Session)]
public sealed class AppsPage(ReadStart read) : Page
{
    private StartView _view = new([], [], false);

    private static readonly Column<MyApp>[] AppColumns =
    [
        new("centre.col.name", static (ref Html h, MyApp a) => h.Text(a.Name)) { Wrap = true },
        new("centre.col.role", static (ref Html h, MyApp a) => h.Text(a.Role)),
    ];

    public override async ValueTask Load(PageContext c)
    {
        var result = await c.Run(read, default);
        if (!result.Ok) { c.Fail(result.Error!); return; }
        _view = result.Value;
    }

    public override void Define(PageBody page)
    {
        page.Title("apps.title");
        if (_view.CanInvite) page.Action(new LinkButton("/invite", "access.invite_link", ButtonKind.Outline) { IconName = Ic.Plus });
        foreach (var r in _view.Requests) page.Add(new Notice("info", new Say("access.waiting", ("app", r.Name))));
        page.Add(new Card("access.my_apps", new Table<MyApp>(_view.Apps, AppColumns, "access.my_apps_empty") { LabelKey = "access.my_apps", Empty = new EmptyState(Ic.Shield, "access.my_apps_empty", "access.my_apps_empty_text") }) { Flush = true });
    }
}

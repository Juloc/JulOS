using Base.Service;
using Base.Ui;
using JulOS.Access;

namespace JulOS.Start;

/// <summary>
/// The start page while JulOS is being rebuilt on the base (docs/ON-BASE.md): for any signed-in person, the apps they have a role in and the requests of theirs that wait (decision 28: a person sees only the apps they have a role in), a link to invite somebody when they may, and the
/// note that the rest is being built. One service call.
/// </summary>
[Page("/", Permissions.Session)]
public sealed class StartPage(ReadStart read) : Page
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
        page.Title("start.title");
        if (_view.CanInvite) page.Action(new LinkButton("/invite", "access.invite_link", ButtonKind.Outline) { IconName = Ic.Plus });
        foreach (var r in _view.Requests) page.Add(new Notice("info", new Say("access.waiting", ("app", r.Name))));
        page.Add(new Card("access.my_apps", new Table<MyApp>(_view.Apps, AppColumns, "access.my_apps_empty") { LabelKey = "access.my_apps", Empty = new EmptyState(Ic.Shield, "access.my_apps_empty", "access.my_apps_empty_text") }) { Flush = true });
        page.Add(new Card("start.card", new El(Tag.P, new T("start.text"))));
    }
}

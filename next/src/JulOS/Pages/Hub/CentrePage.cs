using Base.Service;
using Base.Ui;

namespace JulOS.Hub;

/// <summary>
/// The sign-in centre (step 3c, moved from the dialog "Anmelde-Zentrale" of the old JulOS): the registered apps with their state and roles, the address of the centre, the owner and the signing keys, with a link to each change. The owner of the centre alone (the role of an
/// administrator is not enough, decision 18): every other request is a 403 before anything is read. One service call, one batch.
/// </summary>
[Page("/centre", HubPermissions.Centre)]
public sealed class CentrePage(ReadCentre read) : Page
{
    private CentreView _view = new(false, false, null, null, [], []);

    private static readonly Column<AppView>[] AppColumns =
    [
        new("centre.col.name", static (ref Html h, AppView a) => h.Text(a.Name)) { Link = static (ref Html h, AppView a) => h.SetUrl(Attr.Href, "/centre/apps/", a.Id), Wrap = true },
        new("centre.col.state", static (ref Html h, AppView a) => Badge.Write(ref h, a.Enabled ? "centre.state.on" : "centre.state.off", a.Enabled ? "ok" : "danger")),
        new("centre.col.roles", static (ref Html h, AppView a) => h.Text(string.Join(", ", a.Roles))) { From = ColumnFrom.M },
        new("centre.col.sessions", static (ref Html h, AppView a) => h.Text(a.Sessions.ToString(System.Globalization.CultureInfo.InvariantCulture))) { From = ColumnFrom.M, End = true },
        new("centre.col.secret", static (ref Html h, AppView a) => h.Text(h.When(a.SecretChangedAt))) { From = ColumnFrom.L, PhoneHide = true },
    ];

    private static readonly Column<KeyView>[] KeyColumns =
    [
        new("centre.col.kid", static (ref Html h, KeyView k) => h.Text(k.Kid)),
        new("centre.col.state", static (ref Html h, KeyView k) => Badge.Write(ref h, k.RetiredAt is null ? "centre.key.active" : "centre.key.retired", k.RetiredAt is null ? "ok" : "")),
        new("centre.col.created", static (ref Html h, KeyView k) => h.Text(h.When(k.CreatedAt))) { PhoneHide = true },
    ];

    public override async ValueTask Load(PageContext c)
    {
        var result = await c.Run(read, default);
        if (!result.Ok) { c.Fail(result.Error!); return; }
        _view = result.Value;
    }

    public override void Define(PageBody page)
    {
        page.Title("centre.title").Sub("centre.intro").Action(new LinkButton("/centre/apps/new", "centre.register", ButtonKind.Primary) { IconName = Ic.Plus, Dialog = true });
        if (!_view.Ready) page.Add(new Notice("warn", new T(_view.KeyProblem ? "centre.not_ready.key" : "centre.not_ready.address")));
        page.Add(new Card("centre.apps",
            new Table<AppView>(_view.Apps, AppColumns, "centre.apps_empty")
            {
                LabelKey = "centre.apps",
                // a row opens the app's own page (UI-22); the steps that need no state are in the row menu and open as dialogs over this list
                RowMenu = new TableMenu<AppView>(static a => a.Id,
                    MenuItem.Link("centre.edit", "/centre/apps/{id}/edit", Ic.Edit, dialog: true),
                    MenuItem.Link("centre.new_secret", "/centre/apps/{id}/secret", Ic.Key, dialog: true),
                    MenuItem.Separator(),
                    MenuItem.Link("common.delete", "/centre/apps/{id}/delete", Ic.Trash, danger: true, dialog: true)), Empty = new EmptyState(Ic.Shield, "centre.apps_empty", "centre.apps_empty_text", "/centre/apps/new", "centre.register") }) { Flush = true });
        page.Add(new Card("centre.settings",
            new Facts(
                ("centre.address", _view.Issuer is { } issuer ? new Text(issuer) : new Muted(new T("centre.address_none"))),
                ("centre.owner", _view.OwnerName is { } owner ? new Text(owner) : new Muted(new T("centre.owner_none")))),
            new El(Tag.Div,
                new LinkButton("/centre/address", "centre.change_address", ButtonKind.Outline) { IconName = Ic.Edit, Dialog = true },
                new LinkButton("/centre/owner", "centre.hand_over", ButtonKind.Outline) { IconName = Ic.User, Dialog = true },
                new LinkButton("/centre/tools", "centre.tools", ButtonKind.Outline) { IconName = Ic.Bot },
                new LinkButton("/centre/install", "link.install_button", ButtonKind.Outline) { IconName = Ic.Plus }).Class("cluster")));
        page.Add(new Card("centre.keys",
            new El(Tag.P, new T("centre.keys_text")),
            new Table<KeyView>(_view.Keys, KeyColumns, "centre.keys_empty") { LabelKey = "centre.keys" },
            new El(Tag.Div, new LinkButton("/centre/keys/rotate", "centre.rotate", ButtonKind.Outline) { IconName = Ic.Refresh, Dialog = true }).Class("cluster")));
    }
}

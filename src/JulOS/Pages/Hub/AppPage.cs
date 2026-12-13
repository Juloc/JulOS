using Base.Core;
using Base.Service;
using Base.Ui;
using JulOS.Access;

namespace JulOS.Hub;

/// <summary>One row of the people of an app: the person and the role they have in it now (null: none).</summary>
public sealed record PersonRole(Guid AppId, AppPerson Person, string? Role);

/// <summary>
/// One app of the centre (step 3c): its facts, the actions on it as buttons that lead to a question or a form (each of them is a page, so a visit changes nothing), and the people with the role each has in it, a link to the page that gives, changes or takes away a role.
/// The owner is shown with "admin in every app" and is given nothing. The owner of the centre alone. One service call.
/// </summary>
[Page(CentrePaths.App, HubPermissions.Centre)]
public sealed class AppPage(ReadApp read) : Page
{
    private AppDetail _detail = default!;
    private List<PersonRole> _people = [];
    private string _origin = "";

    private static readonly Column<AppRequest>[] RequestColumns =
    [
        new("centre.col.person", static (ref Html h, AppRequest r) => h.Text(r.Name)) { Link = static (ref Html h, AppRequest r) => h.SetUrl(Attr.Href, "/centre/apps/" + r.AppId + "/requests/", r.UserId) },
        new("access.col.asked", static (ref Html h, AppRequest r) => h.At(r.CreatedAt)) { From = ColumnFrom.M, End = true },
    ];

    private static readonly Column<PersonRole>[] PersonColumns =
    [
        new("centre.col.person", static (ref Html h, PersonRole p) => h.Text(p.Person.Name))
        { Link = static (ref Html h, PersonRole p) => { if (p.Person.Owner) h.SetUrl(Attr.Href, "/centre/apps/", p.AppId); else h.SetUrl(Attr.Href, "/centre/apps/" + p.AppId + "/roles/", p.Person.Id); } },     // the owner is given nothing: their row stays on this page
        new("centre.col.role", static (ref Html h, PersonRole p) =>
        {
            if (p.Person.Owner) h.T("centre.role_owner");
            else if (p.Role is { } role) h.Text(role);
            else h.T("centre.role_none");
        }),
    ];

    public override async ValueTask Load(PageContext c)
    {
        var result = await c.Run(read, c.RouteGuid("id") ?? Guid.Empty);
        if (!result.Ok) { c.Fail(result.Error!); return; }
        _detail = result.Value;
        _origin = c.Origin;
        _people = [.. _detail.People.Select(p => new PersonRole(_detail.App.Id, p, _detail.Assignments.FirstOrDefault(a => a.UserId == p.Id)?.Role))];
    }

    private static IComponent Lines(string[] values) => values.Length == 0 ? new Muted(new T("centre.none")) : new El(Tag.Div, [.. values.Select(v => (IComponent)new El(Tag.Div, new Text(v)).Class("secret"))]);

    public override void Define(PageBody page)
    {
        var a = _detail.App;
        var id = a.Id;
        page.TitleOf(a.Name).Back("/centre").Layout("narrow stack");
        // the steps stand in the head on a computer (InHeadWide), each opens as a dialog over this page (P2 to P4)
        page.Add(new ActionBar(null, null,
            new LinkButton($"/centre/apps/{id}/edit", "centre.edit", ButtonKind.Outline) { IconName = Ic.Edit, Dialog = true },
            new LinkButton($"/centre/apps/{id}/secret", "centre.new_secret", ButtonKind.Outline) { IconName = Ic.Key, Dialog = true },
            a.Enabled ? new LinkButton($"/centre/apps/{id}/block", "centre.block", ButtonKind.Outline) { IconName = Ic.Lock, Dialog = true }
                      : new LinkButton($"/centre/apps/{id}/unblock", "centre.unblock", ButtonKind.Outline) { IconName = Ic.Check, Dialog = true },
            new LinkButton($"/centre/apps/{id}/delete", "common.delete", ButtonKind.QuietDanger) { IconName = Ic.Trash, Dialog = true }) { Pill = true, InHeadWide = true });
        page.Add(new Card(null,
            new Facts(
                ("centre.col.state", new Badge(a.Enabled ? "centre.state.on" : "centre.state.off", a.Enabled ? "ok" : "danger")),
                ("centre.fact.client_id", new CopyText(a.ClientId)),
                ("centre.redirects", Lines(a.RedirectUris)),
                ("centre.post_logout", Lines(a.PostLogoutUris)),
                ("centre.backchannel", a.BackchannelUri is { } uri ? Lines([uri]) : new Muted(new T("centre.none"))),
                ("centre.col.roles", new Text(string.Join(", ", a.Roles))),
                ("centre.col.sessions", new Text(a.Sessions.ToString(System.Globalization.CultureInfo.InvariantCulture))),
                ("centre.fact.secret", new SayAt("centre.fact.secret_at", "date", a.SecretChangedAt)))));
        if (_detail.Link is { } link)
        {
            List<IComponent> body =
            [
                new Facts(
                    ("link.col.origin", new Text(link.Origin)),
                    ("link.col.how", link.InstalledBy is { } store ? new Say("link.how_install", ("store", store)) : new T("link.how_consent")),
                    ("link.col.rights", new Text(string.Join(", ", link.Scopes))),
                    ("link.col.app_id", link.AppId is { } appId ? new Text(appId) : new Muted(new T("centre.none"))),
                    ("centre.col.state", new Badge(link.Live ? "link.live" : "link.revoked", link.Live ? "ok" : "danger")),
                    ("link.col.since", new SayAt("link.since", "date", link.LinkedAt))),
            ];
            // taking the key back is the base's own page (a step whose proof is used up); what the link stood for ends with it (decision 33)
            if (link.Live) body.Add(new El(Tag.Div, new LinkButton($"/settings/connected-apps/{link.ConnectedAppId}/revoke", "link.unlink", ButtonKind.QuietDanger) { IconName = Ic.X }).Class("cluster"));
            page.Add(new Card("link.card", [.. body]));
        }
        page.Add(new Card("access.card",
            new Facts(
                ("access.mode", new T("access.mode." + a.Registration)),
                ("access.default_role", RegistrationModes.DefaultRole(a.Roles, a.DefaultRole) is { } role ? new Text(role) : new Muted(new T("access.default_none"))),
                ("access.link", RegistrationModes.Strangers(a.Registration) ? new CopyText(_origin + "/register?for=" + a.ClientId) : new Muted(new T("access.link_none")))),
            new El(Tag.Div,
                new LinkButton($"/centre/apps/{id}/registration", "access.change", ButtonKind.Outline) { IconName = Ic.Edit, Dialog = true },
                new LinkButton("/invite", "access.invite_link", ButtonKind.Outline) { IconName = Ic.Plus }).Class("cluster")));
        if (_detail.Requests.Count > 0) page.Add(new Card("access.requests", new Table<AppRequest>(_detail.Requests, RequestColumns, "access.requests") { LabelKey = "access.requests" }) { Flush = true });
        page.Add(new Card("centre.people", new Table<PersonRole>(_people, PersonColumns, "centre.people_empty") { LabelKey = "centre.people" }) { Flush = true });
    }
}

/// <summary>The addresses of the pages of the centre, in one place.</summary>
public static class CentrePaths
{
    public const string App = "/centre/apps/{id:guid}";
}

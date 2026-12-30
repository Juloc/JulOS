using Base.Core;
using Base.Service;
using Base.Ui;
using JulOS.Hub;

namespace JulOS.People;

/// <summary>
/// The question before a person's access to one app is taken away at the person's page (the switch turned off): it names the person and the app and says what ends. The owner of the centre alone; a person who has no role in the app, the owner
/// or a missing person has nothing to take, so the visit goes back to the person.
/// </summary>
[Page("/persons/{id:guid}/apps/{app:guid}/off", HubPermissions.Centre, MaxBody = 4096)]
public sealed class PersonAppOffPage(ReadApp read, SetAppRole set) : Page
{
    private AppDetail _app = default!;
    private AppPerson _person = default!;

    public static string Address(Guid person, Guid app) => $"/persons/{person:D}/apps/{app:D}/off";

    private static Guid PersonOf(PageContext c) => c.RouteGuid("id") ?? Guid.Empty;

    private static Guid AppOf(PageContext c) => c.RouteGuid("app") ?? Guid.Empty;

    public override async ValueTask Load(PageContext c)
    {
        var result = await c.Run(read, AppOf(c));
        if (!result.Ok) { c.Fail(result.Error!); return; }
        var id = PersonOf(c);
        if (result.Value.People.FirstOrDefault(p => p.Id == id) is not { Owner: false } person || result.Value.Assignments.All(a => a.UserId != id)) { c.Redirect($"/persons/{id:D}"); return; }
        _app = result.Value;
        _person = person;
    }

    public override async ValueTask<PageResult> Post(PageContext c, FormData form)
    {
        var id = PersonOf(c);
        var result = await c.Run(set, new AppRoleInput(AppOf(c), id, null));
        return result.Ok ? PageResult.Redirect($"/persons/{id:D}", "persons.saved") : PageResult.Again(result.Error!);
    }

    public override void Define(PageBody page)
    {
        page.Title("persons.off_title").AddDialog(new ConfirmDialog("persons.off_title",
            [
                new Muted(new Say(_app.HearsAccessEnd ? "persons.off_text" : "persons.off_text_login", ("name", _person.Name), ("app", _app.Shown.Name))),
            ],
            "persons.off_go", Address(_person.Id, _app.App.Id), $"/persons/{_person.Id:D}", icon: Ic.Lock, problem: Form.Problem)
        { Confirms = SetAppRole.Purpose });
    }
}

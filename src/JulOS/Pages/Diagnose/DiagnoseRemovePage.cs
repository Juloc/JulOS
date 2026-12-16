using Base.Core;
using Base.Service;
using Base.Ui;
using JulOS.Hub;

namespace JulOS.Diagnose;

/// <summary>
/// The question before a link leaves the list of the diagnose page (DIALOG-01, AUTH-15: the press of the question runs <see cref="RemoveLink"/>). A live key is taken back with it, so the question says so for a live link. The owner of the centre alone; a link that is
/// not there is a 404 at the visit, one that went meanwhile leads back to the page.
/// </summary>
[Page(DiagnoseRemovePage.Route, HubPermissions.Centre, MaxBody = 4096)]
public sealed class DiagnoseRemovePage(ReadLinkToRemove read, RemoveLink remove) : Page
{
    public const string Route = "/settings/diagnose/links/{id:guid}/remove";

    public static string For(Guid id) => "/settings/diagnose/links/" + id.ToString("D") + "/remove";

    private LinkToRemove _link = null!;

    private static Guid IdOf(PageContext c) => c.RouteGuid("id") ?? Guid.Empty;

    public override async ValueTask Load(PageContext c)
    {
        var result = await c.Run(read, IdOf(c));
        if (!result.Ok) { c.Fail(result.Error!); return; }
        _link = result.Value;
    }

    public override async ValueTask<PageResult> Post(PageContext c, FormData form)
    {
        var done = await c.Run(remove, IdOf(c));
        if (done.Ok || done.Error!.Code == RemoveLink.Missing.Code) return PageResult.Redirect(DiagnosePage.Address, "diagnose.link_removed");
        return PageResult.Again(done.Error!);
    }

    public override void Define(PageBody page)
    {
        page.Title("diagnose.remove").AddDialog(new ConfirmDialog("diagnose.remove",
            [new Muted(new El(Tag.Strong, new Text(_link.Name + " · " + _link.Origin))), new Muted(_link.Live ? "diagnose.remove_live" : "diagnose.remove_text")],
            "diagnose.remove_go", For(_link.Id), DiagnosePage.Address, danger: true, icon: Ic.Trash, problem: Form.Problem) { Confirms = RemoveLink.Purpose });          // the press of the question is the step's confirmation
    }
}

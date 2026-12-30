using Base.Core;
using Base.Service;

namespace JulOS.Hub;

/// <summary>
/// One app of the centre with the active people and their roles in it, in ONE batch (the page of an app, its form, the question before a role is given). Only the owner may read it. Never the hash of the secret. A missing app is a 404.
/// </summary>
[NoTool("the administration of the sign-in centre is not a tool (TOOL-04)")]
public sealed class ReadApp(JulOS.Desktop.DeskMemory desk) : Service<Guid, AppDetail>
{
    public override ServiceInfo Info => new(Op.Read, HubPermissions.Centre, Area.Admin);

    protected override async ValueTask<Result<AppDetail>> Run(Call<Guid> c)
    {
        var batch = c.Sql.Batch();
        var app = batch.Add(AppRegistry.AppsSql + AppRegistry.OneApp, AppRegistry.ReadApp, c.In);
        var people = batch.Add(AppRegistry.PeopleSql, AppRegistry.ReadPerson);
        var roles = batch.Add(AppRegistry.AssignmentsSql + " where app_id = $1", AppRegistry.ReadAssignment, c.In);
        var requests = batch.Add(AppRegistry.RequestsSql, AppRegistry.ReadRequest, c.In);
        var link = batch.Add(JulOS.Links.LinkStore.ViewSql, JulOS.Links.LinkStore.ReadView, c.In);          // where the app came from, when it is linked (step 4)
        var foreign = batch.Add("select 1 from oidc_apps where id = $1 and kind = 'standard'", static r => r.GetInt32(0), c.In);
        await batch.RunAsync(c.Ct);

        if (!people.Items.Any(p => p.Owner && p.Id == c.UserId)) return CentreErrors.OwnerOnly;
        if (app.Items.Count == 0) return CentreErrors.AppMissing;
        var view = app.Items[0];
        return new AppDetail(view, people.Items, roles.Items, requests.Items, link.Items.FirstOrDefault())
        {
            Shown = view with { Name = desk.NameOf(view.Id, view.Name, c.Caller) },
            HearsAccessEnd = foreign.Items.Count == 0 && view.BackchannelUri is not null,
        };
    }
}

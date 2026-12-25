using Base.Core;
using Base.Service;
using JulOS.Hub;

namespace JulOS.People;

/// <summary>The apps, the roles and the waiting requests of the list of people, in ONE batch (the people themselves are the base's <c>ListPeople</c>). The owner of the centre alone.</summary>
[NoTool("the administration of the people is not a tool (TOOL-04)")]
public sealed class ReadPeopleAccess(JulOS.Desktop.DeskMemory desk) : Service<None, PeopleAccess>
{
    public override ServiceInfo Info => new(Op.Read, HubPermissions.Centre, Area.Admin);

    protected override async ValueTask<Result<PeopleAccess>> Run(Call<None> c)
    {
        var batch = c.Sql.Batch();
        var owner = batch.Add(PeopleSql.Owner, PeopleSql.ReadOwner);
        var apps = batch.Add(PeopleSql.Apps, PeopleSql.ReadApp);
        var roles = batch.Add(PeopleSql.Roles, PeopleSql.ReadRole);
        var invited = batch.Add(PeopleSql.Invited, PeopleSql.ReadRole);
        var requests = batch.Add(PeopleSql.Requests, PeopleSql.ReadRequest);
        await batch.RunAsync(c.Ct);
        if (owner.Items.FirstOrDefault() != c.UserId) return CentreErrors.OwnerOnly;
        return new PeopleAccess(c.UserId, [.. apps.Items.Select(a => a with { Name = desk.NameOf(a.Id, a.Name, c.Caller) })], roles.Items, invited.Items,
            [.. requests.Items.Select(r => r with { AppName = desk.NameOf(r.AppId, r.AppName, c.Caller) })]);
    }
}

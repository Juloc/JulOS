using Base.Core;
using Base.Service;

namespace JulOS.Hub;

/// <summary>The active administrators of JulOS (the owner marked): the people the centre can be handed to (<see cref="SetCentreOwner"/>). Only the owner may read it.</summary>
[NoTool("the administration of the sign-in centre is not a tool (TOOL-04)")]
public sealed class ReadOwnerChoices : Service<None, IReadOnlyList<AppPerson>>
{
    public override ServiceInfo Info => new(Op.Read, HubPermissions.Centre, Area.Admin);

    protected override async ValueTask<Result<IReadOnlyList<AppPerson>>> Run(Call<None> c)
    {
        var people = await c.Sql.QueryAsync(AppRegistry.PeopleSql, AppRegistry.ReadPerson, c.Ct);
        if (!people.Any(p => p.Owner && p.Id == c.UserId)) return CentreErrors.OwnerOnly;
        return people.Where(p => p.Admin).ToList();
    }
}

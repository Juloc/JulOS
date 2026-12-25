using Base.Core;
using Base.Data;
using Base.Service;
using JulOS.Hub;

namespace JulOS.People;

/// <summary>What JulOS knows of one person, in ONE batch: the apps that are on, their roles (given, and those of an open invitation), the signed-in devices and how they sign in. The owner of the centre alone; an unknown person has no sign-in facts (404).</summary>
[NoTool("the administration of the people is not a tool (TOOL-04)")]
public sealed class ReadPersonAccess(JulOS.Desktop.DeskMemory desk) : Service<Guid, PersonAccess>
{
    public override ServiceInfo Info => new(Op.Read, HubPermissions.Centre, Area.Admin);

    protected override async ValueTask<Result<PersonAccess>> Run(Call<Guid> c)
    {
        var batch = c.Sql.Batch();
        var owner = batch.Add(PeopleSql.Owner, PeopleSql.ReadOwner);
        var apps = batch.Add(PeopleSql.Apps, PeopleSql.ReadApp);
        var roles = batch.Add(PeopleSql.Roles + " and r.user_id = $1", PeopleSql.ReadRole, c.In);
        var invited = batch.Add(PeopleSql.Invited + " and i.user_id = $1", PeopleSql.ReadRole, c.In);
        var devices = batch.Add(PeopleSql.Devices, PeopleSql.ReadDevice, c.In);
        var facts = batch.Add("select password_hash <> '', (select count(*) from passkeys p where p.user_id = u.id)::int, totp_confirmed, oidc_sub is not null or hub_sub is not null from users u where u.id = $1",
            static r => new SignInFacts(r.GetBoolean(0), r.GetInt32(1), r.GetBoolean(2), r.GetBoolean(3)), c.In);
        await batch.RunAsync(c.Ct);
        if (owner.Items.FirstOrDefault() != c.UserId) return CentreErrors.OwnerOnly;
        if (facts.Items.Count == 0) return Error.NotFound("people.unknown", "No such person.");
        return new PersonAccess(c.UserId, [.. apps.Items.Select(a => a with { Name = desk.NameOf(a.Id, a.Name, c.Caller) })], roles.Items, invited.Items, devices.Items, facts.Items[0]);
    }
}

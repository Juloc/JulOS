using Base.Core;
using Base.Data;
using Base.Service;
using JulOS.Hub;

namespace JulOS.Access;

/// <summary>
/// The apps the caller may invite to and the roles they may give (<see cref="AccessRules.Choices"/>), in ONE batch: the owner every app that is on with all its roles, anybody else only the apps that let members invite and where they have a role, with the default role (decision 28).
/// Any signed-in person may ask; an empty list is the answer of a person who may invite nobody (the page is a 404 for them).
/// </summary>
[NoTool("the invitation of a person is not a tool (TOOL-04)")]
public sealed class ReadInviteChoices(JulOS.Desktop.DeskMemory desk) : Service<None, InviteChoices>
{
    public override ServiceInfo Info => new(Op.Read, Permissions.Session);

    protected override async ValueTask<Result<InviteChoices>> Run(Call<None> c)
    {
        var batch = c.Sql.Batch();
        var owner = batch.Add($"select coalesce(({IssuerOwner.IdSql}) = $1, false)", r => r.GetBoolean(0), c.UserId);
        var apps = batch.Add(AccessStore.ChoiceSql, AccessStore.ReadChoice, c.UserId);
        await batch.RunAsync(c.Ct);
        var choices = AccessRules.Choices(owner.Items.Count == 1 && owner.Items[0], apps.Items);
        return choices with { Apps = [.. choices.Apps.Select(a => a with { Name = desk.NameOf(a.AppId, a.Name, c.Caller) })] };
    }
}

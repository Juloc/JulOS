using Base.Core;
using Base.Data;
using Base.Service;
using JulOS.Hub;

namespace JulOS.Access;

/// <summary>
/// What the start page shows the person (decision 28): the apps they have a role in and the requests of theirs that wait, in ONE batch, and whether they may invite anybody. A person sees only the apps they have a role in; the owner has <c>admin</c> in every app that is on.
/// A blocked app is not listed. Only the person's own rows are read (DATA-03).
/// </summary>
[NoTool("the start page of a person is not a tool (TOOL-04)")]
public sealed class ReadStart : Service<None, StartView>
{
    public override ServiceInfo Info => new(Op.Read, Permissions.Session);

    protected override async ValueTask<Result<StartView>> Run(Call<None> c)
    {
        var batch = c.Sql.Batch();
        var owner = batch.Add($"select coalesce(({IssuerOwner.IdSql}) = $1, false)", r => r.GetBoolean(0), c.UserId);
        var apps = batch.Add("select a.id, a.name, r.role from oidc_roles r join oidc_apps a on a.id = r.app_id where r.user_id = $1 and a.enabled and r.role = any(a.roles) order by lower(a.name), a.id",
            r => new MyApp(r.GetGuid(0), r.GetString(1), r.GetString(2)), c.UserId);
        var requests = batch.Add("select a.id, a.name from app_requests q join oidc_apps a on a.id = q.app_id where q.user_id = $1 order by lower(a.name)", r => new MyRequest(r.GetGuid(0), r.GetString(1)), c.UserId);
        var choices = batch.Add(AccessStore.ChoiceSql, AccessStore.ReadChoice, c.UserId);
        await batch.RunAsync(c.Ct);
        var isOwner = owner.Items.Count == 1 && owner.Items[0];
        var mine = isOwner ? [.. choices.Items.Select(a => new MyApp(a.AppId, a.Name, RegistrationModes.Admin))] : apps.Items;          // the owner is admin in every app that is on
        return new StartView(mine, requests.Items, AccessRules.Choices(isOwner, choices.Items).Apps.Count > 0);
    }
}

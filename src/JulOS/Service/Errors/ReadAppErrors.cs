using Base.Core;
using Base.Service;
using JulOS.Hub;

namespace JulOS.Errors;

/// <summary>
/// The error reports of ONE app, grouped as the app sends them (<c>app_id</c> is the id of the app's link), the newest <c>last_seen</c> first, <see cref="ErrorPaths.PageSize"/> to a page. The owner of the centre alone (decision 18); there is no page yet, the diagnose page comes later.
/// A missing app is a 404, a page past the end is an empty list.
/// </summary>
[NoTool("the administration of the sign-in centre is not a tool (TOOL-04)")]
public sealed class ReadAppErrors : Service<AppErrorsAsk, AppErrorsView>
{
    public override ServiceInfo Info => new(Op.Read, HubPermissions.Centre, Area.Admin);

    protected override async ValueTask<Result<AppErrorsView>> Run(Call<AppErrorsAsk> c)
    {
        var page = Math.Max(1, c.In.Page);
        var batch = c.Sql.Batch();
        var owner = batch.Add(JulOS.Store.StoreErrors.IsOwnerSql, r => r.GetBoolean(0), c.UserId);
        var app = batch.Add("select name from connected_apps where id = $1", r => r.GetString(0), c.In.AppId);
        await batch.RunAsync(c.Ct);
        if (!owner.Items.Single()) return CentreErrors.OwnerOnly;
        if (app.Items.Count == 0) return ErrorFaults.AppMissing;
        var (groups, total) = await ErrorStore.PageAsync(c.Sql, c.In.AppId, (page - 1) * ErrorPaths.PageSize, ErrorPaths.PageSize, c.Ct);
        return new AppErrorsView(c.In.AppId, app.Items[0], groups, total, page, ErrorPaths.PageSize);
    }
}

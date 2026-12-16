using Base.Accounts;
using Base.Core;
using Base.Service;
using JulOS.Hub;

namespace JulOS.Errors;

/// <summary>
/// Clears the error reports of ONE app: one group (by its fingerprint) or, with none, all of the app's groups. The owner of the centre alone (decision 18); no page yet. A missing app is a 404, a fingerprint of a wrong form is refused; a group that is not there is no fault (the answer is how many rows went,
/// 0 then). The history gets <c>errors.clear</c> with the app, the group or "all" and the number, never a report.
/// </summary>
[NoTool("the administration of the sign-in centre is not a tool (TOOL-04)")]
public sealed class ClearAppErrors(AuditStore audit) : Service<AppErrorsClear, int>
{
    public const string Event = "errors.clear";

    public override ServiceInfo Info => new(Op.Write, HubPermissions.Centre, Area.Admin);

    protected override async ValueTask<Result<int>> Run(Call<AppErrorsClear> c)
    {
        if (!await AppRegistry.IsOwnerAsync(c.Tx, c.UserId, c.Ct)) return CentreErrors.OwnerOnly;
        if (c.In.Fingerprint is { } f && !ErrorRules.FingerprintOk(f)) return ErrorFaults.BadFingerprint;
        var name = (await c.Tx.QueryAsync("select name from connected_apps where id = $1", r => r.GetString(0), c.Ct, c.In.AppId)).FirstOrDefault();
        if (name is null) return ErrorFaults.AppMissing;
        var removed = await ErrorStore.ClearAsync(c.Tx, c.In.AppId, c.In.Fingerprint, c.Ct);
        await audit.AddAsync(c.Tx, c.Caller.Name, Event, c.Client.Address, $"{name} {c.In.Fingerprint ?? "all"} removed={removed}", c.Ct);
        return removed;
    }
}

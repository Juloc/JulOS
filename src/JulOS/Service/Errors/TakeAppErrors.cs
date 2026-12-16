using Base.Core;
using Base.Service;
using JulOS.Links;
using JulOS.Tools;

namespace JulOS.Errors;

/// <summary>
/// The error door (<see cref="ErrorPaths"/>, decision 133): takes the reports of ONE call of an app. The door's check passed a moment ago (a live link with the right <c>report</c>); it is made again here, inside the transaction. Every report is checked by <see cref="ErrorRules"/>: a wrong one is dropped
/// alone and counted, the rest go to <see cref="ErrorStore"/> (a group of the app: counts add up, <c>first_seen</c> stays). The answer says how many were taken and dropped. Nothing of a caller is stored: no address, no person, no key, only the app's id and the report's own fields.
/// </summary>
[NoTool("a door for connected apps, never a tool (TOOL-04)")]
public sealed class TakeAppErrors(TimeProvider clock) : Service<ErrorsTake, DoorAnswer<ErrorsTaken>>
{
    public static readonly DoorRefusal Unauthorized = new(401, "unauthorized", "The key is not valid.");

    public override ServiceInfo Info => ServiceInfo.Door(Op.Write);

    protected override async ValueTask<Result<DoorAnswer<ErrorsTaken>>> Run(Call<ErrorsTake> c)
    {
        var live = await c.Tx.QueryAsync("select 1 from connected_apps where id = $1 and key_hash is not null and revoked_at is null and $2 = any(scopes)", r => r.GetInt32(0), c.Ct, c.In.KeyId, LinkRules.Report);
        if (live.Count == 0) return DoorAnswer<ErrorsTaken>.No(Unauthorized);
        var (kept, taken, dropped) = ErrorRules.ReadAll(c.In.Reports, clock.GetUtcNow());
        if (kept.Count > 0) await ErrorStore.TakeAsync(c.Tx, c.In.KeyId, kept, c.Ct);
        return DoorAnswer<ErrorsTaken>.Yes(new ErrorsTaken(taken, dropped));
    }
}

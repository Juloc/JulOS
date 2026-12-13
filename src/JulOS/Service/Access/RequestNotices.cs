using Base.Core;
using Base.Service;
using JulOS.Hub;

namespace JulOS.Access;

/// <summary>
/// What the notice worker needs for one round (<see cref="RequestNoticeWorker"/>): the owner of the centre, their language and the requests to join an app that nobody was told of yet, in ONE batch. System: the worker of the host calls it, no person and no address.
/// </summary>
public sealed class ReadRequestNotices : Service<None, RequestNotices>
{
    public override ServiceInfo Info => ServiceInfo.System(Op.Read);

    protected override async ValueTask<Result<RequestNotices>> Run(Call<None> c)
    {
        var batch = c.Sql.Batch();
        var requests = batch.Add(AccessStore.UnannouncedSql, AccessStore.ReadUnannounced);
        var owner = batch.Add(IssuerOwner.IdSql, static r => r.IsDBNull(0) ? (Guid?)null : r.GetGuid(0));
        var lang = batch.Add(AccessStore.OwnerLangSql, static r => r.IsDBNull(0) ? null : r.GetString(0));
        await batch.RunAsync(c.Ct);
        return new RequestNotices(owner.Items.FirstOrDefault(), lang.Items.FirstOrDefault(), requests.Items);
    }
}

/// <summary>
/// The request was announced (the owner got the notice, or there is no owner to tell): it is marked and not announced again. Written after the notice went out, so a notice that failed is tried again in the next round. System: the worker of the host calls it.
/// A request that is gone (answered meanwhile) is not an error.
/// </summary>
public sealed class MarkRequestAnnounced : Service<AppRequestKey, None>
{
    public override ServiceInfo Info => ServiceInfo.System(Op.Write);

    protected override async ValueTask<Result<None>> Run(Call<AppRequestKey> c)
    {
        await AccessStore.MarkAnnouncedAsync(c.Tx, c.In.UserId, c.In.AppId, c.Ct);
        return new None();
    }
}

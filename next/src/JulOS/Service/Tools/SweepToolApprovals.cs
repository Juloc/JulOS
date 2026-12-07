using Base.Core;
using Base.Service;

namespace JulOS.Tools;

/// <summary>
/// The minute of the approvals (moved from the old <c>ToolProposalStore.TickAsync</c>): approved requests not used inside their 5 minutes expire, used ones without an end for 15 minutes fail, the values of every finished request are wiped, and a "yes for this chat" that ran
/// out is marked ended, so the lists and the one-open-grant rule agree. System: the worker of the host calls it (<see cref="ToolSweepWorker"/>), no person and no address. How many rows changed state.
/// </summary>
public sealed class SweepToolApprovals(TimeProvider clock) : Service<None, int>
{
    public override ServiceInfo Info => ServiceInfo.System(Op.Write);

    protected override async ValueTask<Result<int>> Run(Call<None> c)
    {
        var now = clock.GetUtcNow();
        return await ToolProposals.SweepAsync(c.Tx, now, c.Ct) + await ChatGrants.SweepAsync(c.Tx, now, c.Ct);
    }
}

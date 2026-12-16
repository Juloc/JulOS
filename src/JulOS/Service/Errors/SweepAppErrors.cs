using Base.Core;
using Base.Service;

namespace JulOS.Errors;

/// <summary>The daily sweep of the error reports (decision 132): the groups no app has seen again for <see cref="ErrorPaths.Retention"/> are deleted. System: <see cref="ErrorSweepWorker"/> calls it, no person and no address. How many groups went.</summary>
public sealed class SweepAppErrors(TimeProvider clock) : Service<None, int>
{
    public override ServiceInfo Info => ServiceInfo.System(Op.Write);

    protected override async ValueTask<Result<int>> Run(Call<None> c) => await ErrorStore.SweepAsync(c.Tx, clock.GetUtcNow() - ErrorPaths.Retention, c.Ct);
}

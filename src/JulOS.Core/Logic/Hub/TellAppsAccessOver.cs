using Base.Accounts;
using Base.Data;

namespace JulOS.Hub;

/// <summary>
/// A person is blocked or deleted: every app of the family is told that their access ENDED, inside the very transaction in which base ends their sessions and keys here (<see cref="IAccessEnding"/>), before the person's row changes or goes.
/// Their sessions at the apps end as after every ended session (the worker finds their grants).
/// </summary>
public sealed class TellAppsAccessOver(TimeProvider clock) : IAccessEnding
{
    public async Task EndAsync(SqlTx tx, Guid person, CancellationToken ct) =>
        await tx.ExecAsync(IssuerFlow.AccessOverSql, ct, null, person, "access_over", clock.GetUtcNow());
}

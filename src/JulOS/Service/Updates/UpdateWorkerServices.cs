using Base.Accounts;
using Base.Core;
using Base.Data;
using Base.Service;
using JulOS.Hosts;
using JulOS.Store;

namespace JulOS.Updates;

/// <summary>What a look at a running job found (the worker's poll): the new steps and, when it ended, its state and outcome.</summary>
public sealed record JobLook(Guid Id, UpdateProgress Progress);

/// <summary>What the worker takes to the notices: to send, and what is marked after it was sent (an <c>available</c> notice marks its item and version, the others their job).</summary>
public sealed record UpdateNoticeBatch(IReadOnlyList<UpdateNotice> Notices);

/// <summary>
/// Makes the stored list what the docker app's catalog and the agents say (the worker's round, every quarter hour; a request never asks them). The catalog is null when the docker app could not be asked: the app rows stay as they were. The agents come from the database,
/// the shipped agent file from <see cref="AgentRelease"/>. System: the worker of the host calls it.
/// </summary>
public sealed class RefreshUpdates(TimeProvider clock) : Service<UpdateSnapshot, None>
{
    public override ServiceInfo Info => ServiceInfo.System(Op.Write);

    protected override async ValueTask<Result<None>> Run(Call<UpdateSnapshot> c)
    {
        var now = clock.GetUtcNow();
        var wanted = UpdateRules.WaitingAgents(await UpdateStore.AgentsAsync(c.Tx, c.Ct), c.In.Agent);
        if (c.In.Apps is { } apps) wanted.AddRange(UpdateRules.WaitingApps(apps));
        await UpdateStore.ReplaceAsync(c.Tx, wanted, c.In.Apps is not null, now, c.Ct);
        await UpdateStore.SweepAsync(c.Tx, now, c.Ct);
        return new None();
    }
}

/// <summary>The jobs that run, for the worker's poll. System, a read.</summary>
public sealed class ReadRunningUpdateJobs : Service<None, IReadOnlyList<UpdateJob>>
{
    public override ServiceInfo Info => ServiceInfo.System(Op.Read);

    protected override async ValueTask<Result<IReadOnlyList<UpdateJob>>> Run(Call<None> c) => await UpdateStore.RunningJobsAsync(c.Sql, c.Ct);
}

/// <summary>Keeps what a look at a job found. System, a write.</summary>
public sealed class SaveUpdateJob(TimeProvider clock) : Service<JobLook, None>
{
    public override ServiceInfo Info => ServiceInfo.System(Op.Write);

    protected override async ValueTask<Result<None>> Run(Call<JobLook> c)
    {
        await UpdateStore.SaveJobAsync(c.Tx, c.In.Id, c.In.Progress, clock.GetUtcNow(), c.Ct);
        return new None();
    }
}

/// <summary>The notices that wait: an item with a version nobody was told of, a job that ended well or was put back. System, a read.</summary>
public sealed class ReadUpdateNotices : Service<None, UpdateNoticeBatch>
{
    public override ServiceInfo Info => ServiceInfo.System(Op.Read);

    protected override async ValueTask<Result<UpdateNoticeBatch>> Run(Call<None> c) =>
        new UpdateNoticeBatch([.. await UpdateStore.EndedAsync(c.Sql, c.Ct), .. await UpdateStore.AvailableAsync(c.Sql, c.Ct)]);          // the newest last: it is the one that stays
}

/// <summary>A notice was sent: it is marked, so it is never sent again (the item and version for <c>available</c>, the job for the others). System, a write.</summary>
public sealed class MarkUpdateNoticed(TimeProvider clock) : Service<UpdateNotice, None>
{
    public override ServiceInfo Info => ServiceInfo.System(Op.Write);

    protected override async ValueTask<Result<None>> Run(Call<UpdateNotice> c)
    {
        if (c.In.Kind == "available") await UpdateStore.MarkAnnouncedAsync(c.Tx, c.In.ItemId, c.In.To, clock.GetUtcNow(), c.Ct);
        else if (c.In.JobId is { } job) await UpdateStore.MarkNoticedAsync(c.Tx, job, c.Ct);
        return new None();
    }
}

/// <summary>Who lost a notice, with the number of unread ones they have now.</summary>
public sealed record NoticesTidied(IReadOnlyList<(Guid Person, int Unread)> People);

/// <summary>Takes away the update notices that are superseded or settled (<see cref="UpdateNotices.Stale"/>), also those of earlier versions of JulOS; no other notice is touched. System, a write.</summary>
public sealed class TidyUpdateNotices : Service<None, NoticesTidied>
{
    public override ServiceInfo Info => ServiceInfo.System(Op.Write);

    protected override async ValueTask<Result<NoticesTidied>> Run(Call<None> c)
    {
        var rows = await UpdateStore.NoticeRowsAsync(c.Tx, c.Ct);
        if (rows.Count == 0) return new NoticesTidied([]);
        var stale = UpdateNotices.Stale(rows, await UpdateStore.OfferedAsync(c.Tx, c.Ct), await UpdateStore.JobItemsAsync(c.Tx, c.Ct));
        var people = new List<(Guid, int)>();
        foreach (var person in stale.GroupBy(r => r.Person))
        {
            foreach (var row in person) await NotificationStore.DismissAsync(c.Tx, row.Person, row.Id, c.Ct);
            people.Add((person.Key, (await c.Tx.QueryAsync(NotificationStore.UnreadSql, r => (int)r.GetInt64(0), c.Ct, person.Key))[0]));
        }
        return new NoticesTidied(people);
    }
}

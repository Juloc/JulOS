using Base.Accounts;
using Base.Data;
using JulOS.Links;
using Npgsql;

namespace JulOS.Store;

/// <summary>
/// One round of the poll of the store (decisions 37 to 40): every install that still runs asks the docker app what its job says and keeps the answer (<see cref="StoreStore.SaveJobAsync"/>); a job the docker app does not know any more ends as <c>lost</c>, one that never ended as
/// <c>timeout</c>; the codes long past their end are removed. A docker app that does not answer changes nothing (the next round asks again). Gives how many rows were touched.
/// </summary>
public static class InstallPoll
{
    public static async Task<int> RunOnceAsync(NpgsqlDataSource db, DockerAppClient client, ConnectStore connect, StoreSettings settings, TimeProvider clock, CancellationToken ct, Base.Web.LiveHub? hub = null, StoreMemory? memory = null, AuditStore? audit = null)
    {
        List<RunningInstall> running;
        await using (var read = await SqlTx.BeginAsync(db, ct)) running = await StoreStore.RunningAsync(read, ct);
        var touched = 0;
        DockerSession? session = null;
        string? closed = null;
        if (running.Count > 0)
        {
            try { session = await client.OpenAsync(await settings.ReadAsync(ct), ct); }
            catch (DockerAppException e) { closed = e.Code; }
        }
        foreach (var row in running)
        {
            var now = clock.GetUtcNow();
            DockerJob? job = null;
            string? gone = null;
            try { job = session is null ? throw new DockerAppException(closed ?? "docker_off") : await session.JobAsync(row.Remote, ct); }
            catch (DockerAppException e) when (e.Code == "not_found") { gone = "lost"; }
            catch (DockerAppException) { /* not reachable now: the row stays as it is */ }
            // a job that never ended is over after GiveUpAfter, whether the docker app could be asked or keeps answering without an outcome (SD-07)
            if (gone is null && job?.Outcome is null && now - row.Started > StoreStore.GiveUpAfter) gone = "timeout";
            if (job is null && gone is null) continue;
            await using var tx = await SqlTx.BeginAsync(db, ct);
            if (gone is not null) await StoreStore.GiveUpAsync(tx, row.Id, gone, now, ct);
            else
            {
                await StoreStore.SaveJobAsync(tx, row.Id, job!, now, ct);
                // the link goes only when the uninstall has succeeded, in the same transaction as its outcome (SD-06); a failed or timed-out one keeps it
                if (row.Kind == "uninstall" && StoreRules.Succeeded(job!.Outcome)) await StoreStore.RevokeLinksAsync(tx, connect, row.App, row.Origin, ct);
            }
            await tx.CommitAsync(ct);
            hub?.PublishRegion(InstallJob.Topic, InstallJob.RegionName);          // the progress panel asks its part again (a round that changed nothing costs the panel one equal answer)
            touched++;
        }
        // "Update all" (decision 150): the next waiting app starts when no job runs any more
        if (memory is not null && audit is not null && memory.Next() is { } next)
        {
            await using var tx = await SqlTx.BeginAsync(db, ct);
            if ((await StoreStore.RunningAsync(tx, ct)).Count == 0)
            {
                var started = await Reinstall.StartAsync(tx, client, audit, clock, next.App, next.User, next.Name, next.Address, ct);
                if (started.Ok) { await tx.CommitAsync(ct); memory.Done(next.App); hub?.PublishRegion(InstallJob.Topic, InstallJob.RegionName); }
                else if (started.Error!.Code == "store.renew_waits") memory.Clear();          // the docker app no longer keeps the settings: nothing of the list is started
                else if (started.Error!.Code is not ("store.install_busy" or "store.busy" or "store.docker_unreachable")) memory.Done(next.App);          // one that can never start is left out; a busy or absent docker app is asked again
            }
        }
        await using (var purge = await SqlTx.BeginAsync(db, ct))
        {
            await InstallCodes.PurgeAsync(purge, clock.GetUtcNow() - LinkRules.CodeRetention, ct);
            await purge.CommitAsync(ct);
        }
        return touched;
    }
}

using Npgsql;

namespace JulOS.Store;

/// <summary>Every 3 seconds: asks the docker app how the installs that run are doing (<see cref="InstallPoll"/>) and removes the install codes that ran out. A failure of a round does not stop the worker; the rows are the record.</summary>
public sealed class InstallPollWorker(NpgsqlDataSource db, DockerAppClient client, Base.Accounts.ConnectStore connect, StoreSettings settings, TimeProvider clock, ILogger<InstallPollWorker> log, Base.Web.LiveHub hub, StoreMemory memory, Base.Accounts.AuditStore audit) : BackgroundService
{
    public static readonly TimeSpan Every = TimeSpan.FromSeconds(3);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(Every);
        do
        {
            try { await InstallPoll.RunOnceAsync(db, client, connect, settings, clock, stoppingToken, hub, memory, audit); }
            catch (OperationCanceledException) { return; }
            catch (Exception e) { log.LogWarning(e, "Store: the installs could not be polled."); }
        }
        while (await timer.WaitForNextTickAsync(stoppingToken).ConfigureAwait(false));
    }
}

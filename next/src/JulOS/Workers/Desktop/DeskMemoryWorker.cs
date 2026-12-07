using Npgsql;

namespace JulOS.Desktop;

/// <summary>Keeps <see cref="DeskMemory"/> current: it loads again every 20 seconds, and 1.5 seconds after a poke (so the change that poked has committed). A failure of a round is logged and tried again; the old list stays.</summary>
public sealed class DeskMemoryWorker(DeskMemory memory, NpgsqlDataSource db, ILogger<DeskMemoryWorker> log) : BackgroundService
{
    public static readonly TimeSpan Every = TimeSpan.FromSeconds(20), AfterPoke = TimeSpan.FromMilliseconds(1500);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        try
        {
            while (!stoppingToken.IsCancellationRequested)
            {
                if (await memory.WaitAsync(Every, stoppingToken)) await Task.Delay(AfterPoke, stoppingToken);
                try { await memory.LoadAsync(db, stoppingToken); }
                catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { return; }
                catch (Exception e) { log.LogWarning(e, "Desktop: the apps could not be read."); }
            }
        }
        catch (OperationCanceledException) { /* the server stops */ }
    }
}

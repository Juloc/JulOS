namespace JulOS.Desktop;

/// <summary>Reads the <c>/api/about</c> of the linked apps for their widgets (decision 68): a first round 10 seconds after the start (the list of apps is loaded then), then every 5 minutes. A failure of a round is logged and tried again; the old answers stay until they are an hour old.</summary>
public sealed class AboutWorker(AboutMemory about, DeskMemory desk, AboutClient client, ILogger<AboutWorker> log) : BackgroundService
{
    public static readonly TimeSpan First = TimeSpan.FromSeconds(10), Every = TimeSpan.FromMinutes(5);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        try
        {
            await Task.Delay(First, stoppingToken);
            using var timer = new PeriodicTimer(Every);
            do
            {
                try { await about.RefreshAsync(client, desk.Origins(), stoppingToken); }
                catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { return; }
                catch (Exception e) { log.LogWarning(e, "Desktop: the widgets of the apps could not be read."); }
            }
            while (await timer.WaitForNextTickAsync(stoppingToken));
        }
        catch (OperationCanceledException) { /* the server stops */ }
    }
}

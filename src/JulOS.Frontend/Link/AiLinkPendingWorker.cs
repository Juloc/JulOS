namespace JulOS.Frontend.Link;

/// <summary>Stuendlich: versucht noch einmal, die Eintraege in der KI-App zu entfernen, die beim Entkoppeln nicht erreichbar war (<see cref="AiLinkService.RetryPendingAsync"/>), bis es gelingt.</summary>
internal sealed class AiLinkPendingWorker(AiLinkService link, ILogger<AiLinkPendingWorker> log) : BackgroundService
{
    public static readonly TimeSpan Every = TimeSpan.FromHours(1);

    protected override async Task ExecuteAsync(CancellationToken stop)
    {
        while (!stop.IsCancellationRequested)
        {
            try { await Task.Delay(Every, stop); await link.RetryPendingAsync(stop); }
            catch (OperationCanceledException) when (stop.IsCancellationRequested) { }
            catch (Exception e) { log.LogWarning(e, "KI-App: vorgemerkte Eintraege konnten nicht geprueft werden"); }
        }
    }
}

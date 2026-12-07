using JulOS.Backend.Services;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace JulOS.Workers;

/// <summary>
/// Taegliche Sicherung zur eingestellten Uhrzeit (Ortszeit des Servers). Fehlt beim Start ein frischer Auszug (neue Installation, Server war zur Sicherungszeit aus),
/// kommt zwei Minuten spaeter ein Nachholer. Nach einem erfolgreichen Lauf folgt, wenn der letzte Wiederherstellungstest ueber sieben Tage her ist (oder seit dem Start keiner lief), ein neuer. Nach einem Fehler wird nach einer Stunde noch einmal versucht, nicht erst am naechsten Tag.
/// </summary>
public sealed class BackupWorker(BackupService backup, TimeProvider clock, ILogger<BackupWorker> log) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        backup.Initialize();
        if (!backup.CanRun) return;
        log.LogInformation("Backup an: täglich {Time} nach {Dir}, {Days} Tage aufbewahrt.", backup.Options.Time.ToString("HH:mm"), backup.Options.Dir, backup.Options.KeepDays);
        try
        {
            var wait = backup.Overdue() ? TimeSpan.FromMinutes(2) : BackupService.NextRun(clock.GetUtcNow(), clock.LocalTimeZone, backup.Options.Time) - clock.GetUtcNow();
            for (;;)
            {
                await Task.Delay(wait, stoppingToken);
                try
                {
                    await backup.RunAsync(stoppingToken);
                    if (backup.RestoreTestDue()) await backup.RestoreTestAsync(stoppingToken);   // Fehler stehen im Status und im Log, das Backup bleibt davon unberuehrt
                    wait = BackupService.NextRun(clock.GetUtcNow(), clock.LocalTimeZone, backup.Options.Time) - clock.GetUtcNow();
                }
                catch (Exception e) when (e is not OperationCanceledException)
                {
                    wait = TimeSpan.FromHours(1);                      // der Fehler steht schon im Log und im Status
                }
            }
        }
        catch (OperationCanceledException) { /* Herunterfahren */ }
    }
}

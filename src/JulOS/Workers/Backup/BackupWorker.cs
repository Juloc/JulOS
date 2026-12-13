using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace JulOS.Backup;

/// <summary>
/// The daily backup at the set time (the clock of the server's time zone). It looks every 30 seconds (the settings are read again each time, so a new time or a switch applies without a restart). After a start with no fresh dump (a new installation, or the server was off
/// at the time) a run follows two minutes later; after a failure that left no dump the next try is in an hour (a dump whose key files could not be written counts as made: the status says so); after a success the weekly restore test follows when none ran for seven days (<see cref="BackupRunner.RestoreTestDue"/>). A failure is in the status and the log, and never stops the worker.
/// The rules of the times are <see cref="BackupSchedule"/> (pure, tested); nothing is written when the backup is switched off.
/// </summary>
public sealed class BackupWorker(BackupRunner runner, BackupSettings settings, BackupStatusStore status, TimeProvider clock, ILogger<BackupWorker> log) : BackgroundService
{
    public static readonly TimeSpan Every = TimeSpan.FromSeconds(30);

    private readonly BackupSchedule _schedule = new(clock.LocalTimeZone);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(Every);
        do
        {
            try { await StepAsync(stoppingToken); }
            catch (OperationCanceledException) { return; }
            catch (Exception e) { log.LogWarning(e, "Backup: a round of the worker failed."); }
        }
        while (await timer.WaitForNextTickAsync(stoppingToken).ConfigureAwait(false));
    }

    /// <summary>One look (public for a test, which steps by hand with a steered clock).</summary>
    public async Task StepAsync(CancellationToken ct)
    {
        var cfg = await settings.ReadAsync(ct);
        var now = clock.GetUtcNow();
        if (!cfg.Enabled) { _schedule.Reset(); return; }
        if (_schedule.DueAt is null)
        {
            var overdue = (BackupFiles.Dumps(runner.Paths.Dir).FirstOrDefault()?.When ?? DateTimeOffset.MinValue) < now.AddHours(-25);
            _schedule.Begin(now, overdue, cfg.Time);
            try { BackupFiles.EnsureFolder(runner.Paths.Dir); } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { /* FolderProblem says it */ }
            if (BackupFiles.FolderProblem(runner.Paths.Dir) is { } problem)
            {
                await status.BackupFailedAsync(problem, runner.Paths.Dir, ct);
                log.LogWarning("Backup is on but the folder does not do ({Problem}): nothing is saved until the folder is writable (docs/BACKUP.md).", problem);
            }
            return;
        }
        if (!_schedule.Due(now, cfg.Time)) return;
        var outcome = await runner.RunAsync(ct);
        if (!outcome.DumpWritten) { _schedule.Failed(now); return; }          // no dump: try again in an hour. A dump with trouble in its key files is no reason for another dump: it is said in the status and the next run tries the files again
        _schedule.Succeeded(now, cfg.Time);
        if (BackupRunner.RestoreTestDue(await status.GetAsync(ct), now)) await runner.RestoreTestAsync(ct);          // its failure is a status; the backup is untouched
    }
}

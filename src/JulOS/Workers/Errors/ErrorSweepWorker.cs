using Base.Core;
using Base.Service;

namespace JulOS.Errors;

/// <summary>
/// One round of <see cref="SweepAppErrors"/> a day (the first one five minutes after the start). A failure of a round does not stop the worker. The sweep of the approvals (<c>ToolSweepWorker</c>) runs every minute for rows that live minutes; this one is its own worker so a daily job
/// does not ride on a minute timer.
/// </summary>
public sealed class ErrorSweepWorker(IServiceScopeFactory scopes, SweepAppErrors sweep, ILogger<ErrorSweepWorker> log) : BackgroundService
{
    public static readonly TimeSpan Every = TimeSpan.FromDays(1), First = TimeSpan.FromMinutes(5);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        try { await Task.Delay(First, stoppingToken); }
        catch (OperationCanceledException) { return; }
        using var timer = new PeriodicTimer(Every);
        do
        {
            try
            {
                await using var scope = scopes.CreateAsyncScope();
                await scope.ServiceProvider.GetRequiredService<RequestScope>().Run(sweep, default(None), stoppingToken);
            }
            catch (OperationCanceledException) { return; }
            catch (Exception e) { log.LogWarning(e, "Errors: the old reports could not be swept."); }
        }
        while (await timer.WaitForNextTickAsync(stoppingToken).ConfigureAwait(false));
    }
}

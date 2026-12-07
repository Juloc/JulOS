using Base.Core;
using Base.Service;

namespace JulOS.Tools;

/// <summary>One round of <see cref="SweepToolApprovals"/> every minute. A failure of a round does not stop the worker. It runs the service the way a request does (<see cref="RequestScope"/>), so the framework's rules hold.</summary>
public sealed class ToolSweepWorker(IServiceScopeFactory scopes, SweepToolApprovals sweep, ILogger<ToolSweepWorker> log) : BackgroundService
{
    public static readonly TimeSpan Every = TimeSpan.FromMinutes(1);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(Every);
        do
        {
            try
            {
                await using var scope = scopes.CreateAsyncScope();
                await scope.ServiceProvider.GetRequiredService<RequestScope>().Run(sweep, default(None), stoppingToken);
            }
            catch (OperationCanceledException) { return; }
            catch (Exception e) { log.LogWarning(e, "Tools: the approvals could not be swept."); }
        }
        while (await timer.WaitForNextTickAsync(stoppingToken).ConfigureAwait(false));
    }
}

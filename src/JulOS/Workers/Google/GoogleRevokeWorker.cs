using Base.Core;
using Base.Service;

namespace JulOS.Google;

/// <summary>Every minute: tries the revokes of deleted people again that an app did not take, and sweeps old registered starts (<see cref="RetryGoogleRevokes"/>). A failure of a round does not stop the worker.</summary>
public sealed class GoogleRevokeWorker(IServiceScopeFactory scopes, RetryGoogleRevokes retry, ILogger<GoogleRevokeWorker> log) : BackgroundService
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
                await scope.ServiceProvider.GetRequiredService<RequestScope>().Run(retry, default(None), stoppingToken);
            }
            catch (OperationCanceledException) { return; }
            catch (Exception e) { log.LogWarning(e, "The queue of Google revokes could not be worked."); }
        }
        while (await timer.WaitForNextTickAsync(stoppingToken).ConfigureAwait(false));
    }
}

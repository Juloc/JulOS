using Base.Core;
using Base.Service;

namespace JulOS.Hub;

/// <summary>Delivers the logout tokens of the sign-in centre: one round every 3 seconds (<see cref="DeliverLogoutTokens"/>). A failure of a round does not stop the worker. It runs the service the way the base runs one for a request: through a <see cref="RequestScope"/>.</summary>
public sealed class IssuerLogoutWorker(IServiceScopeFactory scopes, DeliverLogoutTokens deliver, ILogger<IssuerLogoutWorker> log) : BackgroundService
{
    public static readonly TimeSpan Every = TimeSpan.FromSeconds(3);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(Every);
        do
        {
            try
            {
                await using var scope = scopes.CreateAsyncScope();
                await scope.ServiceProvider.GetRequiredService<RequestScope>().Run(deliver, default(None), stoppingToken);
            }
            catch (OperationCanceledException) { return; }
            catch (Exception e) { log.LogWarning(e, "Sign-in centre: the logout tokens could not be delivered."); }
        }
        while (await timer.WaitForNextTickAsync(stoppingToken).ConfigureAwait(false));
    }
}

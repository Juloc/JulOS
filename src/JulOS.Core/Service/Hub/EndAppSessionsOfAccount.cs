using Base.Accounts;
using Base.Core;
using Base.Service;

namespace JulOS.Hub;

/// <summary>
/// An account left the active place of a browser (switch, another account, sign-out; several accounts): what its session gave to the apps ends now, the session itself stays. The grants go into the logout queue as for one ended session, its codes and access tokens go,
/// and the queue is sent at once; the person waits for it at most <see cref="Wait"/>. What did not arrive stays queued and keeps the app closed on that browser (<see cref="IssuerFlow.ClosedAppsAsync"/>).
/// </summary>
public sealed class EndAppSessionsOfAccount(IssuerFlow flow, IServiceScopeFactory scopes, DeliverLogoutTokens deliver, TimeProvider clock, IHostApplicationLifetime life, ILogger<EndAppSessionsOfAccount> log) : IAccountSwitch
{
    public static readonly TimeSpan Wait = TimeSpan.FromSeconds(3);

    public async ValueTask LeavingAsync(AccountLeft left, CancellationToken ct)
    {
        // not the request's token: once the account is aside this must happen, whether the browser waits or not
        if (await flow.LeaveAsync(left.SessionId, left.Browser, clock.GetUtcNow(), CancellationToken.None) == 0) return;
        var round = Task.Run(async () =>
        {
            try
            {
                await using var scope = scopes.CreateAsyncScope();
                await scope.ServiceProvider.GetRequiredService<RequestScope>().Run(deliver, default(None), life.ApplicationStopping);
            }
            catch (OperationCanceledException) { /* the server stops: the queue stays */ }
            catch (Exception e) { log.LogWarning(e, "Sign-in centre: the logout tokens of a switched account could not be sent at once, the worker goes on."); }
        }, CancellationToken.None);
        try { await round.WaitAsync(Wait, ct); }
        catch (TimeoutException) { /* a slow app: the switch goes on, the app stays closed */ }
    }
}

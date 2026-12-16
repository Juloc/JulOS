using Base.Core;
using Base.Service;
using JulOS.Desktop;

namespace JulOS.Store;

/// <summary>
/// Every 10 minutes, the roles of the foreign clients (decision 129): for each client the docker app's door made, reads the app's own <c>GET {origin}/api</c> (<see cref="AboutClient.DeclaredRolesAsync"/>: bounded, guarded) and, when it declares a list of roles, makes them the client's roles
/// (<see cref="ApplyForeignRoles"/>). An app that does not answer or declares no usable list keeps the roles it has (the defaults of a new client, else the last list read). A failing client does not stop the others and a failing round is tried again at the next tick. The first round runs
/// 30 seconds after the start. The services run the way a request runs them (<see cref="RequestScope"/>); this class has no SQL of its own (SVC-01).
/// </summary>
public sealed class ForeignRolesWorker(IServiceScopeFactory scopes, AboutClient about, ILogger<ForeignRolesWorker> log) : BackgroundService
{
    public static readonly TimeSpan First = TimeSpan.FromSeconds(30), Every = TimeSpan.FromMinutes(10);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        try
        {
            await Task.Delay(First, stoppingToken);
            using var timer = new PeriodicTimer(Every);
            do
            {
                try { await RoundAsync(stoppingToken); }
                catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { return; }
                catch (Exception e) { log.LogWarning("The roles of the foreign apps could not be read ({Type})", e.GetType().Name); }
            }
            while (await timer.WaitForNextTickAsync(stoppingToken));
        }
        catch (OperationCanceledException) { /* the server stops */ }
    }

    /// <summary>One round over every foreign client; gives how many clients changed their roles.</summary>
    public async Task<int> RoundAsync(CancellationToken ct)
    {
        await using var scope = scopes.CreateAsyncScope();
        var run = scope.ServiceProvider.GetRequiredService<RequestScope>();
        var list = await run.Run(scope.ServiceProvider.GetRequiredService<ReadForeignClients>(), default(None), ct);
        if (!list.Ok) throw new InvalidOperationException(list.Error!.Code);
        var changed = 0;
        foreach (var client in list.Value)
        {
            if (await about.DeclaredRolesAsync(client.Origin, ct) is not { } roles) continue;          // nothing usable: the roles stay
            var applied = await run.Run(scope.ServiceProvider.GetRequiredService<ApplyForeignRoles>(), new ForeignRolesSet(client.Id, roles), ct);
            if (!applied.Ok) log.LogWarning("The roles of a foreign app could not be set ({Code})", applied.Error!.Code);
            else if (applied.Value) changed++;
        }
        return changed;
    }
}

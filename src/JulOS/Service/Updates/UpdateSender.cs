using JulOS.Hosts;
using JulOS.Store;

namespace JulOS.Updates;

/// <summary>
/// Sends the order of a reserved update, outside any transaction and on times of its own, NOT the request's: a caller that gives up does not cut an order off half way. A store app is a <c>replace</c> install at the docker app; when that call runs out of time after it went out, the job is KEPT
/// without the docker app's job (it ends <c>lost</c>): the reinstall may be running. Every connected agent of a machine is told to fetch the new file (<see cref="AgentUpdater"/>), each with its own limit and its own failure: a link that does not answer or breaks counts as not taken
/// and does not undo what another took. The roles that must come back with the version are those that TOOK the order.
/// </summary>
public sealed class UpdateSender(DockerAppClient docker, StoreSettings settings, AgentLinks links, AgentUpdater updater, AgentRelease release, TimeProvider clock, ILogger<UpdateSender> log)
{
    /// <summary>The limit of the calls to the docker app (its own client gives up after 15 seconds).</summary>
    public static readonly TimeSpan Limit = TimeSpan.FromSeconds(60);

    public async Task<UpdateSent> SendAsync(UpdateReservation r)
    {
        try { return r.Item.Kind == UpdateRules.Agent ? await SendAgentAsync(r) : await SendAppAsync(r); }
        catch (DockerAppException e) { return No(UpdateRefusals.Docker(e)); }
        catch (Exception e) when (e is not OutOfMemoryException) { return No(UpdateRefusals.Failed); }
    }

    private async Task<UpdateSent> SendAppAsync(UpdateReservation r)
    {
        using var limit = new CancellationTokenSource(Limit);
        var session = await docker.OpenAsync(await settings.ReadAsync(limit.Token), limit.Token);
        // what the docker app would install NOW must be the version the item names, and higher than the one that runs: never another one, never a downgrade;
        // and it must keep what a person changed, as said at this very read (a renew writes the stack file anew)
        var entry = (await session.AppsAsync(limit.Token)).Apps.FirstOrDefault(a => a.Id == r.Item.App);
        if (entry is not { Installed: true, RenewKeeps: true } || entry.Version != r.Item.To || !UpdateRules.IsNewer(entry.Version, entry.RunningVersion)) return No(UpdateRefusals.Changed);
        string? remote = null;
        try { remote = await session.StartAsync(new DockerStart(r.Item.App!, null, null, null, null, Replace: true), limit.Token); }
        catch (DockerAppException e) when (e.MaybeSent) { log.LogWarning("Update {Item}: the docker app did not answer the order in time, the job is kept", r.Item.Id); }
        return new UpdateSent(null, remote, [], UpdateSteps.Starting(UpdateRules.App, clock.GetUtcNow()));
    }

    private async Task<UpdateSent> SendAgentAsync(UpdateReservation r)
    {
        var connected = r.Item.MachineId is { } host && r.Item.UserId is { } user ? links.Of(host, user) : [];
        if (connected.Count == 0) return No(UpdateRefusals.Unreachable);
        if (release.Latest() is { } file && file.Version != r.Item.To) return No(UpdateRefusals.Changed);          // the file this server ships now is what the agent would fetch
        string? first = null;
        List<string> taken = [];
        foreach (var link in connected)
        {
            try
            {
                using var limit = new CancellationTokenSource(AgentLink.UpdateTotal);
                var outcome = await updater.UpdateAsync(link, limit.Token);
                if (outcome.Ok) taken.Add(link.Role);
                else first ??= outcome.Code;
            }
            catch (Exception e) when (e is not OutOfMemoryException)
            {
                log.LogWarning("Update {Item}: the {Role} agent did not take the order ({Type})", r.Item.Id, link.Role, e.GetType().Name);
                first ??= "unreachable";
            }
        }
        return taken.Count == 0 ? No(UpdateRefusals.Agent(first)) : new UpdateSent(null, null, taken, UpdateSteps.FromAgent(UpdateSteps.AgentPhase.Ordered, null, clock.GetUtcNow()).Steps);
    }

    private static UpdateSent No(JulOS.Tools.DoorRefusal refusal) => new(refusal, null, [], []);
}

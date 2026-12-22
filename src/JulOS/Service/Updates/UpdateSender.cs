using JulOS.Hosts;
using JulOS.Store;

namespace JulOS.Updates;

/// <summary>
/// Sends the order of a reserved update, outside any transaction and on a time of its own (<see cref="Limit"/>), NOT the request's: a caller that gives up does not cut an order off half way. A store app is a <c>replace</c> install at the docker app; every connected agent of a machine is told to
/// fetch the new file (<see cref="AgentUpdater"/>). For an agent the roles that must come back with the version are those that took the order AND those that were behind (one that did not take it keeps the job from reading done).
/// </summary>
public sealed class UpdateSender(DockerAppClient docker, StoreSettings settings, AgentLinks links, AgentUpdater updater, TimeProvider clock)
{
    public static readonly TimeSpan Limit = TimeSpan.FromSeconds(60);

    public async Task<UpdateSent> SendAsync(UpdateReservation r)
    {
        using var limit = new CancellationTokenSource(Limit);
        try
        {
            var now = clock.GetUtcNow();
            if (r.Item.Kind != UpdateRules.Agent)
            {
                var session = await docker.OpenAsync(await settings.ReadAsync(limit.Token), limit.Token);
                var remote = await session.StartAsync(new DockerStart(r.Item.App!, null, null, null, null, Replace: true), limit.Token);
                return new UpdateSent(null, remote, [], UpdateSteps.Starting(UpdateRules.App, now));
            }
            var connected = r.Item.MachineId is { } host && r.Item.UserId is { } user ? links.Of(host, user) : [];
            if (connected.Count == 0) return No(UpdateRefusals.Unreachable);
            string? first = null;
            List<string> taken = [];
            foreach (var link in connected)
            {
                var outcome = await updater.UpdateAsync(link, limit.Token);
                if (outcome.Ok) taken.Add(link.Role);
                else first ??= outcome.Code;
            }
            return taken.Count == 0 ? No(UpdateRefusals.Agent(first)) : new UpdateSent(null, null, [.. taken.Union(r.Behind)], UpdateSteps.FromAgent(UpdateSteps.AgentPhase.Ordered, null, now).Steps);
        }
        catch (DockerAppException e) { return No(UpdateRefusals.Docker(e)); }
        catch (Exception e) when (e is not OutOfMemoryException) { return No(UpdateRefusals.Failed); }
    }

    private static UpdateSent No(JulOS.Tools.DoorRefusal refusal) => new(refusal, null, [], []);
}

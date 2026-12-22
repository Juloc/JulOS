using Base.Core;
using Base.Service;
using JulOS.Hosts;
using JulOS.Hub;
using JulOS.Store;
using JulOS.Tools;

namespace JulOS.Updates;

/// <summary>The refusals of the updates door: stable codes with English texts (the door's reader is an app, not a person). An item the person may not see is <see cref="NotFound"/>, the same answer as one that does not exist.</summary>
public static class UpdateRefusals
{
    public static readonly DoorRefusal NoPerson = new(404, "unknown_person", "No such person."), NotFound = new(404, "not_found", "No such update."), BadRequest = new(400, "bad_request", "The body must be a JSON object: {\"id\"}."),
        NotYet = new(409, "not_yet", "This update has no button yet."), Running = new(409, "running", "This update is running."), Unreachable = new(502, "unreachable", "The machine's agent is not connected."),
        Failed = new(502, "failed", "The update could not be started.");

    /// <summary>A refusal of the docker app: its own fixed code (a busy install is <c>install_busy</c>), 409 for what the person can change, 502 for a connection that failed.</summary>
    public static DoorRefusal Docker(DockerAppException e) => new(e.Code.StartsWith("docker_", StringComparison.Ordinal) || e.Code == "failed" ? 502 : 409, e.Code, "The docker app did not start the update.");

    /// <summary>A refusal of the agent's update (<see cref="UpdateOutcome.Code"/>): too old, current and no file are the person's to see (409, 503), the rest is the agent.</summary>
    public static DoorRefusal Agent(string? code) => code switch
    {
        "no_file" => new(503, "no_file", "This server ships no agent file."),
        "too_old" => new(409, "too_old", "The agent is too old to update itself; set it up again."),
        "current" => new(409, "current", "The agent is up to date."),
        "unreachable" => Unreachable,
        _ => new(502, "refused", "The agent did not take the order."),
    };
}

/// <summary>The waiting updates a person may see (the door <c>GET /api/updates/v1</c>): what the worker stored. The owner of the centre sees every item, another person only the agents of their own machines; an unknown person, a blocked one and one with no role in the calling app are one answer.</summary>
[NoTool("a door for connected apps, never a tool (TOOL-04)")]
public sealed class ReadUpdatesForApp : Service<UpdateAsk, DoorAnswer<UpdateList>>
{
    public override ServiceInfo Info => ServiceInfo.Door(Op.Read);

    protected override async ValueTask<Result<DoorAnswer<UpdateList>>> Run(Call<UpdateAsk> c)
    {
        if (await PersonSubs.FindInAppAsync(c.Sql, c.In.Sub, c.In.AppId, c.Ct) is not { } person) return DoorAnswer<UpdateList>.No(UpdateRefusals.NoPerson);
        var owner = await UpdateStore.IsOwnerAsync(c.Sql, person, c.Ct);
        var items = UpdateRules.Visible(await UpdateStore.ListAsync(c.Sql, c.Ct), person, owner);
        return DoorAnswer<UpdateList>.Yes(new UpdateList(items, await UpdateStore.CheckedAtAsync(c.Sql, c.Ct)));
    }
}

/// <summary>
/// Starts the update of one item (<c>POST /api/updates/v1/start</c>, no step-up: the button is the yes). A store app is reinstalled at the docker app (<c>replace</c>); the agents of a machine are told to update by the <see cref="AgentUpdater"/>; JulOS itself and the system apps answer
/// <c>not_yet</c> until the docker app has its door. One job per item at a time. The job is kept with its first steps; the worker follows it from there.
/// </summary>
[NoTool("a door for connected apps, never a tool (TOOL-04)")]
public sealed class StartUpdateForApp(DockerAppClient docker, AgentLinks links, AgentUpdater updater, TimeProvider clock) : Service<UpdateAsk, DoorAnswer<StartedUpdate>>
{
    public override ServiceInfo Info => ServiceInfo.Door(Op.Write);

    protected override async ValueTask<Result<DoorAnswer<StartedUpdate>>> Run(Call<UpdateAsk> c)
    {
        if (await PersonSubs.FindInAppAsync(c.Tx, c.In.Sub, c.In.AppId, c.Ct) is not { } person) return DoorAnswer<StartedUpdate>.No(UpdateRefusals.NoPerson);
        var owner = await UpdateStore.IsOwnerAsync(c.Tx, person, c.Ct);
        if (c.In.Id is not { Length: > 0 } id || await UpdateStore.FindItemForUpdateAsync(c.Tx, id, c.Ct) is not { } item || !UpdateRules.CanSee(item, person, owner)) return DoorAnswer<StartedUpdate>.No(UpdateRefusals.NotFound);
        if (UpdateRules.StartRefusal(item) is { } why) return DoorAnswer<StartedUpdate>.No(why == "running" ? UpdateRefusals.Running : UpdateRefusals.NotYet);
        var now = clock.GetUtcNow();
        var job = new UpdateJob(Guid.CreateVersion7(), item.Id, item.Kind, null, item.MachineId, item.UserId, item.Name, item.To, item.From, person, UpdateRules.Running, [], null, now, null, false);
        if (item.Kind == UpdateRules.Agent)
        {
            var link = item.MachineId is { } host && item.UserId is { } user ? links.Of(host, user) : [];
            if (link.Count == 0) return DoorAnswer<StartedUpdate>.No(UpdateRefusals.Unreachable);
            UpdateOutcome? first = null, taken = null;
            foreach (var l in link)
            {
                var outcome = await updater.UpdateAsync(l, c.Ct);
                first ??= outcome;
                if (outcome.Ok) taken ??= outcome;
            }
            if (taken is null) return DoorAnswer<StartedUpdate>.No(UpdateRefusals.Agent(first?.Code));
            job = job with { Steps = UpdateSteps.FromAgent(UpdateSteps.AgentPhase.Ordered, null, now).Steps };
        }
        else
        {
            try
            {
                var session = await docker.OpenAsync(StoreSettings.Parse(await c.Tx.QueryAsync(StoreSettings.ConfigSql, StoreSettings.ReadRow, c.Ct)), c.Ct);
                job = job with { Remote = await session.StartAsync(new DockerStart(item.App!, null, null, null, null, Replace: true), c.Ct), Steps = UpdateSteps.Starting(UpdateRules.App, now) };
            }
            catch (DockerAppException e) { return DoorAnswer<StartedUpdate>.No(UpdateRefusals.Docker(e)); }
        }
        await UpdateStore.AddJobAsync(c.Tx, job, c.Ct);
        return DoorAnswer<StartedUpdate>.Yes(new StartedUpdate(job.Id));
    }
}

/// <summary>One job as the person may see it (<c>GET /api/updates/v1/jobs/{jobId}</c>): the five steps and the outcome, as the worker stored them. The owner sees every job, another person only the jobs of the agents of their own machines.</summary>
[NoTool("a door for connected apps, never a tool (TOOL-04)")]
public sealed class ReadUpdateJobForApp : Service<UpdateAsk, DoorAnswer<UpdateJob>>
{
    public override ServiceInfo Info => ServiceInfo.Door(Op.Read);

    protected override async ValueTask<Result<DoorAnswer<UpdateJob>>> Run(Call<UpdateAsk> c)
    {
        if (await PersonSubs.FindInAppAsync(c.Sql, c.In.Sub, c.In.AppId, c.Ct) is not { } person) return DoorAnswer<UpdateJob>.No(UpdateRefusals.NoPerson);
        if (!Guid.TryParse(c.In.Id, out var id) || await UpdateStore.FindJobAsync(c.Sql, id, c.Ct) is not { } job) return DoorAnswer<UpdateJob>.No(UpdateRefusals.NotFound);
        var owner = await UpdateStore.IsOwnerAsync(c.Sql, person, c.Ct);
        return owner || (job.Kind == UpdateRules.Agent && job.UserId == person) ? DoorAnswer<UpdateJob>.Yes(job) : DoorAnswer<UpdateJob>.No(UpdateRefusals.NotFound);
    }
}

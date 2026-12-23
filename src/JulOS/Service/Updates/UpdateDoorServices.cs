using Base.Accounts;
using Base.Core;
using Base.Data;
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
        NotYet = new(409, "not_yet", "This update has no button yet."), Running = new(409, "running", "This update is running."), Changed = new(409, "changed", "Another version waits now; read the list again."), Unreachable = new(502, "unreachable", "The machine's agent is not connected."),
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

/// <summary>
/// The history lines of the door (like <c>store.install</c>): <see cref="Start"/> once for a start whose order went out (the person the app named, the app, what, from, to); <see cref="Refused"/> for a start refused because the person is unknown or may not start this,
/// or because the app's key has no right <c>updates</c>, at most once an hour per key and reason, so a caller in a loop cannot fill the history. Never the sub or the key.
/// </summary>
public static class UpdateHistory
{
    public const string Start = "updates.start", Refused = "updates.refused";

    public static bool FirstThisHour(Hits hits, Guid appKey, string reason) => hits.Allow("updates-refused:" + appKey.ToString("N") + ":" + reason, 1, TimeSpan.FromHours(1));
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
        var asking = await UpdateStore.AskingAsync(c.Sql, c.Ct);
        items = [.. items.Select(i => i.State == UpdateRules.Running && asking.FirstOrDefault(a => a.Item == i.Id) is { Item: not null } a ? i with { State = UpdateRules.Asks, AnswerUrl = a.Url } : i)];
        return DoorAnswer<UpdateList>.Yes(new UpdateList(items, await UpdateStore.CheckedAtAsync(c.Sql, c.Ct)));
    }
}

/// <summary>
/// The first part of a start (<c>POST /api/updates/v1/start</c>, no step-up: the button is the yes): the checks, then the job is written and the item marked running, in a SHORT transaction, so the row is not locked while the order goes out (<see cref="UpdateSender"/>) and a sent order
/// always has its job. JulOS itself and the system apps answer <c>not_yet</c> until the docker app has its door. One job per item at a time.
/// </summary>
[NoTool("a door for connected apps, never a tool (TOOL-04)")]
public sealed class ReserveUpdateForApp(AuditStore audit, Hits hits, TimeProvider clock) : Service<UpdateAsk, DoorAnswer<UpdateReservation>>
{
    public override ServiceInfo Info => ServiceInfo.Door(Op.Write);

    protected override async ValueTask<Result<DoorAnswer<UpdateReservation>>> Run(Call<UpdateAsk> c)
    {
        var (appName, appOrigin) = await UpdateStore.AppAsync(c.Tx, c.In.AppId, c.Ct);
        if (await PersonSubs.FindInAppAsync(c.Tx, c.In.Sub, c.In.AppId, c.Ct) is not { } person)
        {
            if (UpdateHistory.FirstThisHour(hits, c.In.AppId, "unknown_person")) await audit.AddAsync(c.Tx, appName, UpdateHistory.Refused, c.Client.Address, $"unknown person, app={appOrigin}", c.Ct);
            return DoorAnswer<UpdateReservation>.No(UpdateRefusals.NoPerson);
        }
        var who = await UpdateStore.NameOfAsync(c.Tx, person, c.Ct);
        var owner = await UpdateStore.IsOwnerAsync(c.Tx, person, c.Ct);
        if (c.In.Id is not { Length: > 0 } id || await UpdateStore.FindItemForUpdateAsync(c.Tx, id, c.Ct) is not { } item) return DoorAnswer<UpdateReservation>.No(UpdateRefusals.NotFound);
        if (!UpdateRules.CanSee(item, person, owner))
        {
            if (UpdateHistory.FirstThisHour(hits, c.In.AppId, "not_allowed")) await audit.AddAsync(c.Tx, who, UpdateHistory.Refused, c.Client.Address, $"no right to start {item.Name} ({item.Id}), app={appOrigin}", c.Ct);
            return DoorAnswer<UpdateReservation>.No(UpdateRefusals.NotFound);
        }
        if (item.State == UpdateRules.Done && item.JobId is { } last && await UpdateStore.FindJobAsync(c.Tx, last, c.Ct) is { } finished)
            return DoorAnswer<UpdateReservation>.Yes(new UpdateReservation(finished, item, who, appOrigin, Finished: true));
        if (UpdateRules.StartRefusal(item) is { } why) return DoorAnswer<UpdateReservation>.No(why == "running" ? UpdateRefusals.Running : UpdateRefusals.NotYet);
        var now = clock.GetUtcNow();
        var job = new UpdateJob(Guid.CreateVersion7(), item.Id, item.Kind, null, item.MachineId, item.UserId, item.Name, item.To, item.From, person, UpdateRules.Running, UpdateSteps.Waiting(item.Kind), null, now, null, false, []);
        await UpdateStore.AddJobAsync(c.Tx, job, c.Ct);
        return DoorAnswer<UpdateReservation>.Yes(new UpdateReservation(job, item, who, appOrigin));
    }
}

/// <summary>The second write of a start: the order went out (the job keeps what to follow) or was refused (the job is gone, the item as it was).</summary>
[NoTool("a door for connected apps, never a tool (TOOL-04)")]
public sealed class SettleUpdateForApp(AuditStore audit, TimeProvider clock) : Service<UpdateSettle, None>
{
    public override ServiceInfo Info => ServiceInfo.Door(Op.Write);

    protected override async ValueTask<Result<None>> Run(Call<UpdateSettle> c)
    {
        var (reservation, sent) = c.In;
        if (sent.Refusal is null)
        {
            var job = reservation.Job;
            var page = sent.Remote is { } remote && job.Kind == UpdateRules.App ? await AddPageAsync(c, reservation, remote) : null;
            await UpdateStore.SentAsync(c.Tx, job.Id, sent.Remote, sent.Roles, sent.Steps, page, c.Ct);
            await audit.AddAsync(c.Tx, reservation.Who, UpdateHistory.Start, c.Client.Address, $"{job.Name} ({job.ItemId}) from {job.From ?? "?"} to {job.To}, app={reservation.AppOrigin}", c.Ct);
        }
        else await UpdateStore.UndoAsync(c.Tx, reservation.Job.Id, reservation.Item, c.Ct);
        return new None();
    }

    /// <summary>The job of the docker app is kept as a reinstall of the store too: its page shows it and leads to the docker app's question (<c>/store/installs/{id}</c>, the owner of the centre). Gives the address of that page, null when the centre has no address.</summary>
    private async ValueTask<string?> AddPageAsync(Call<UpdateSettle> c, UpdateReservation r, string remote)
    {
        var app = r.Item.App!;
        var last = (await c.Tx.QueryAsync("select label, host, origin, reach, protected from store_installs where app = $1 and kind in ('install', 'connect') order by started_at desc limit 1",
            x => (Label: x.GetString(0), Host: x.TextOrNull(1), Origin: x.TextOrNull(2), Reach: x.TextOrNull(3), Protected: x.GetBoolean(4)), c.Ct, app)).Cast<(string Label, string? Host, string? Origin, string? Reach, bool Protected)?>().FirstOrDefault();
        var id = Ids.New();
        await StoreStore.AddAsync(c.Tx, id, "reinstall", app, last?.Label ?? r.Item.Name, last?.Host, last?.Origin, last?.Reach, last?.Protected ?? false, remote, r.Job.StartedBy, clock.GetUtcNow(), c.Ct);
        var centre = StoreSettings.Parse(await c.Tx.QueryAsync(StoreSettings.ConfigSql, StoreSettings.ReadRow, c.Ct)).Issuer;
        return centre is not null && ConnectRules.OriginOf(centre) is { } origin ? origin + "/store/installs/" + id.ToString("D") : null;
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

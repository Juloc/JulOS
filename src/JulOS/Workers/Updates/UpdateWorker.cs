using Base.Accounts;
using Base.Core;
using Base.Service;
using Base.Ui;
using Base.Web;
using Base.Web.Notifications;
using JulOS.Hosts;
using JulOS.Store;

namespace JulOS.Updates;

/// <summary>
/// The worker of the updates (docs/UPDATES-DOOR.md, decision 21.12: a request never asks the docker app or the agents). Every few seconds one round: every quarter hour <see cref="RefreshAsync"/> makes the stored list what the docker app's catalog and the agents say; <see cref="FollowAsync"/> looks at
/// each job that runs (the docker app's job, or the agent's link coming back with the new version) and keeps its steps; <see cref="NoticesAsync"/> sends the notices that wait (available, done, put back) through the base's <see cref="Notifier"/> and marks each after it went out.
/// A failure is logged and tried again in the next round; a docker app that does not answer changes nothing. It has no SQL of its own: services read and write (SVC-01).
/// </summary>
public sealed class UpdateWorker(IServiceScopeFactory scopes, DockerAppClient docker, StoreSettings settings, AgentRelease release, AgentLinks links, Notifier notifier, TextCatalog texts, TimeProvider clock,
    JulOS.Desktop.DeskMemory desk, LiveHub live, RefreshUpdates refresh, TidyUpdateNotices tidy, ReadRunningUpdateJobs running, SaveUpdateJob save, ReadUpdateNotices read, MarkUpdateNoticed mark, ILogger<UpdateWorker> log) : BackgroundService
{
    public static readonly TimeSpan Every = TimeSpan.FromSeconds(3), RefreshEvery = TimeSpan.FromMinutes(15);

    /// <summary>An agent that does not come back with the new version within this time is a failed update (<c>no_reconnect</c>).</summary>
    public static readonly TimeSpan AgentWait = TimeSpan.FromMinutes(3);

    /// <summary>A job without word that its order arrived (the server stopped, the connection broke) is looked at after this time: an agent's fails, a store app's is settled by asking the docker app what runs.</summary>
    public static readonly TimeSpan UnsentWait = TimeSpan.FromMinutes(5);

    /// <summary>A store app whose order may have arrived and that still runs the old version after this time is <c>lost</c>; the docker app is asked once a minute until then.</summary>
    public static readonly TimeSpan MaybeWait = TimeSpan.FromMinutes(30), AskEvery = TimeSpan.FromMinutes(1);

    private DateTimeOffset _askedAt = DateTimeOffset.MinValue;

    private DateTimeOffset _nextRefresh = DateTimeOffset.MinValue;
    private TimeSpan _backoff = TimeSpan.Zero;
    private bool _noticesDue = true;
    private volatile bool _listStale;

    /// <summary>Makes the list again at the next round (a start found that the list names another version than the source would install).</summary>
    public void RefreshSoon() => _listStale = true;

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(Every);
        try
        {
            do
            {
                try { await RoundAsync(stoppingToken); }
                catch (Exception e) when (e is not OperationCanceledException) { log.LogWarning("The updates could not be checked ({Type})", e.GetType().Name); }
            }
            while (await timer.WaitForNextTickAsync(stoppingToken).ConfigureAwait(false));
        }
        catch (OperationCanceledException) { }
    }

    /// <summary>One round. The three parts stand alone: one that fails is logged and does not stop the others; a failed refresh waits longer each time (1 minute, doubling, at most <see cref="RefreshEvery"/>).</summary>
    public async Task RoundAsync(CancellationToken ct)
    {
        if (_listStale || clock.GetUtcNow() >= _nextRefresh)
        {
            _listStale = false;
            if (await TryAsync("list", () => RefreshAsync(ct))) { _backoff = TimeSpan.Zero; _nextRefresh = clock.GetUtcNow() + RefreshEvery; _noticesDue = true; }
            else
            {
                _backoff = _backoff == TimeSpan.Zero ? TimeSpan.FromMinutes(1) : _backoff * 2 < RefreshEvery ? _backoff * 2 : RefreshEvery;
                _nextRefresh = clock.GetUtcNow() + _backoff;
            }
        }
        await TryAsync("jobs", async () => { if (await FollowAsync(ct) > 0) { if (_backoff == TimeSpan.Zero) _nextRefresh = DateTimeOffset.MinValue; _noticesDue = true; } });          // a job ended: the list is made again at once
        if (_noticesDue) await TryAsync("notices", async () => { _noticesDue = false; await NoticesAsync(ct); });
    }

    private async Task<bool> TryAsync(string part, Func<Task> run)
    {
        try { await run(); return true; }
        catch (Exception e) when (e is not OperationCanceledException and not OutOfMemoryException)
        {
            log.LogWarning("The updates could not be checked: {Part} ({Type})", part, e.GetType().Name);
            if (part == "notices") _noticesDue = true;
            return false;
        }
    }

    private static T Value<T>(Result<T> r) => r.Ok ? r.Value : throw new InvalidOperationException(r.Error!.Code);

    /// <summary>Asks the docker app for its catalog (null when it does not answer: the app rows stay) and writes the list.</summary>
    public async Task RefreshAsync(CancellationToken ct)
    {
        IReadOnlyList<DockerApp>? apps = null;
        try { apps = (await (await docker.OpenAsync(await settings.ReadAsync(ct), ct)).AppsAsync(ct)).Apps; }
        catch (DockerAppException) { /* not connected or not reachable: the app rows stay as they were */ }
        if (apps is not null) desk.RememberNames(apps);
        if (apps is not null) desk.StorePictures = apps.Where(a => a.HasIcon).Select(a => a.Id).ToHashSet(StringComparer.Ordinal);
        await using var scope = scopes.CreateAsyncScope();
        Value(await scope.ServiceProvider.GetRequiredService<RequestScope>().Run(refresh, new UpdateSnapshot(apps, release.Latest()), ct));
    }

    /// <summary>Looks at every job that runs and keeps what it found. Gives how many jobs ended.</summary>
    public async Task<int> FollowAsync(CancellationToken ct)
    {
        await using var scope = scopes.CreateAsyncScope();
        var run = scope.ServiceProvider.GetRequiredService<RequestScope>();
        var jobs = Value(await run.Run(running, default(None), ct));
        if (jobs.Count == 0) return 0;
        DockerSession? session = null;
        string? closed = null;
        if (jobs.Any(j => j.Kind != UpdateRules.Agent))
        {
            try { session = await docker.OpenAsync(await settings.ReadAsync(ct), ct); }
            catch (DockerAppException e) { closed = e.Code; }
        }
        // the jobs without a job of the docker app are settled by what runs: asked for once, not every round
        IReadOnlyList<DockerApp>? runs = null;
        var time = clock.GetUtcNow();
        if (session is not null && time - _askedAt >= AskEvery && jobs.Any(j => !j.Sent && j.Kind != UpdateRules.Agent && time - j.StartedAt > UnsentWait))
        {
            _askedAt = time;
            try { runs = (await session.AppsAsync(ct)).Apps; }
            catch (DockerAppException) { /* not reachable now: the jobs stay */ }
        }
        var ended = 0;
        foreach (var job in jobs)
        {
            var now = clock.GetUtcNow();
            UpdateProgress? progress = !job.Sent ? LookAtUnsent(job, runs, now)
                : job.Kind == UpdateRules.Agent ? LookAtAgent(job, now) : await LookAtDockerAsync(job, session, closed, now, ct);
            if (progress is null || (progress.State == UpdateRules.Running && progress.Asks == job.Asks && UpdateStore.StepsJson(progress.Steps) == UpdateStore.StepsJson(job.Steps))) continue;
            Value(await run.Run(save, new JobLook(job.Id, progress), ct));
            if (progress.State != UpdateRules.Running) ended++;
        }
        return ended;
    }

    /// <summary>A job without word of its order: an agent's is lost after <see cref="UnsentWait"/>. A store app's is done when the app runs the version (or higher), lost when it still does not after <see cref="MaybeWait"/>; a docker app that cannot be asked changes nothing until the store's own limit.</summary>
    private static UpdateProgress? LookAtUnsent(UpdateJob job, IReadOnlyList<DockerApp>? runs, DateTimeOffset now)
    {
        var age = now - job.StartedAt;
        if (age <= UnsentWait) return null;
        if (job.Kind == UpdateRules.Agent) return UpdateSteps.Gave(job.Kind, job.Steps, "lost", now);
        if (runs is null) return age > StoreStore.GiveUpAfter ? UpdateSteps.Gave(job.Kind, job.Steps, "timeout", now) : null;
        if (runs.FirstOrDefault(a => UpdateRules.AppId(a.Id) == job.ItemId) is { } app && UpdateRules.Compare(app.RunningVersion, job.To) is >= 0) return UpdateSteps.Confirmed(job.Kind, job.Steps, now);
        return age > MaybeWait ? UpdateSteps.Gave(job.Kind, job.Steps, "lost", now) : null;
    }

    /// <summary>The agents are back when EVERY role of the job has a link that says the new version (or higher); they are lost when that did not happen in <see cref="AgentWait"/>. A current agent of another role says nothing about the one that was ordered.</summary>
    private UpdateProgress? LookAtAgent(UpdateJob job, DateTimeOffset now)
    {
        var back = job.HostId is { } host && job.Roles!.All(role => UpdateRules.Compare(links.Status(host, role)?.Version, job.To) is >= 0);
        if (back) return UpdateSteps.FromAgent(UpdateSteps.AgentPhase.Reconnected, job.Steps, now);
        return now - job.StartedAt > AgentWait ? UpdateSteps.FromAgent(UpdateSteps.AgentPhase.NoReconnect, job.Steps, now) : null;
    }

    private static async Task<UpdateProgress?> LookAtDockerAsync(UpdateJob job, DockerSession? session, string? closed, DateTimeOffset now, CancellationToken ct)
    {
        UpdateProgress? progress = null;
        try
        {
            var docker = session is null ? throw new DockerAppException(closed ?? "docker_off") : await session.JobAsync(job.Remote!, ct);
            progress = UpdateSteps.FromDocker(docker, job.Steps, now);
        }
        catch (DockerAppException e) when (e.Code == "not_found") { return UpdateSteps.Gave(UpdateRules.App, job.Steps, "lost", now); }
        catch (DockerAppException) { /* not reachable now: the job stays as it is */ }
        // a job that never ended is over after the time the store gives up (SD-07), whether the docker app could be asked or keeps answering without an outcome
        return (progress is null || progress.State == UpdateRules.Running) && now - job.StartedAt > StoreStore.GiveUpAfter ? UpdateSteps.Gave(UpdateRules.App, job.Steps, "timeout", now) : progress;
    }

    /// <summary>Sends the notices that wait; each is marked after its notice went out, so a failure is tried again in the next round.</summary>
    public async Task NoticesAsync(CancellationToken ct)
    {
        await using var scope = scopes.CreateAsyncScope();
        var run = scope.ServiceProvider.GetRequiredService<RequestScope>();
        foreach (var n in Value(await run.Run(read, default(None), ct)).Notices)
        {
            try
            {
                if (!n.Gone) await notifier.SendAsync(n.Person, UpdateNotices.Draft(texts.For(n.Lang), n), ct);          // an account that is gone is told nothing: marked and dropped
                Value(await run.Run(mark, n, ct));
            }
            catch (Exception e) when (e is not OperationCanceledException) { log.LogWarning("A notice of an update could not be sent ({Type})", e.GetType().Name); _noticesDue = true; }
        }
        // after the sending: one notice for each app or machine, and none for an update that is done or offered no more; the open pages take the new number
        foreach (var (person, unread) in Value(await run.Run(tidy, default(None), ct)).People)
            live.Publish(Notifier.Topic(person), Notifier.EventName, $"{{\"id\":0,\"unread\":{unread}}}");
    }
}

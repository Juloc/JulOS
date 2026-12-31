using System.Text.Json;
using Base.Data;
using JulOS.Hub;
using Npgsql;

namespace JulOS.Updates;

/// <summary>
/// The statements of the updates list (tables <c>update_items</c>, <c>update_jobs</c>, <c>update_announced</c>, docs/UPDATES-DOOR.md). A read of the door takes what the worker stored; the writes take the transaction of their service and never open one (SVC-01). The list and the jobs are the centre's:
/// who may see a row is decided by <see cref="UpdateRules"/> on what these statements give (the door names the person, DATA-03: an agent item carries its machine's owner and is shown to nobody else but the owner of the centre). The steps are kept as JSON written here (no reflection JSON).
/// </summary>
public static class UpdateStore
{
    public const string ItemColumns = "id, kind, host_id, machine, app, name, from_version, to_version, security, restart, size, system, state, job_id, user_id";

    private static UpdateItem ReadItem(NpgsqlDataReader r) => new(r.GetString(0), r.GetString(1), r.IsDBNull(2) ? null : r.GetGuid(2), r.GetString(3), r.TextOrNull(4), r.GetString(5), r.TextOrNull(6), r.GetString(7), r.GetBoolean(8), r.GetBoolean(9),
        r.IsDBNull(10) ? null : r.GetInt64(10), r.GetBoolean(11), r.GetString(12), r.IsDBNull(13) ? null : r.GetGuid(13), r.IsDBNull(14) ? null : r.GetGuid(14));

    public static async ValueTask<List<UpdateItem>> ListAsync(ISqlRead sql, CancellationToken ct) =>
        await sql.QueryAsync($"select {ItemColumns} from update_items order by case kind when 'julos' then 0 when 'app' then 1 else 2 end, machine, name, id", ReadItem, ct);

    public static async ValueTask<UpdateItem?> FindItemAsync(ISqlRead sql, string id, CancellationToken ct) =>
        (await sql.QueryAsync($"select {ItemColumns} from update_items where id = $1", ReadItem, ct, id)).FirstOrDefault();

    /// <summary>The item, locked for the rest of the transaction (a start takes it, so two starts of one item cannot both pass).</summary>
    public static async ValueTask<UpdateItem?> FindItemForUpdateAsync(SqlTx tx, string id, CancellationToken ct) =>
        (await tx.QueryAsync($"select {ItemColumns} from update_items where id = $1 for update", ReadItem, ct, id)).FirstOrDefault();

    public static async ValueTask<DateTimeOffset?> CheckedAtAsync(ISqlRead sql, CancellationToken ct) =>
        (await sql.QueryAsync("select max(checked_at) from update_items", r => r.IsDBNull(0) ? (DateTimeOffset?)null : r.Time(0), ct)).FirstOrDefault();

    /// <summary>Whether the person is the owner of the centre (the same rule as <see cref="IssuerOwner"/>; a read only).</summary>
    public static async ValueTask<bool> IsOwnerAsync(ISqlRead sql, Guid person, CancellationToken ct) =>
        (await sql.QueryAsync($"select coalesce(({IssuerOwner.IdSql}) = $1, false)", r => r.GetBoolean(0), ct, person))[0];

    /// <summary>Every agent of every machine of an active person, the host role first: a machine waits when any of its agents is behind (the worker's read, never a door's).</summary>
    public static async ValueTask<List<AgentCandidate>> AgentsAsync(ISqlRead sql, CancellationToken ct) =>
        await sql.QueryAsync("select h.id, h.user_id, h.name, a.version from hosts h join agents a on a.host_id = h.id join users u on u.id = h.user_id and u.state = 'active' and u.hub_ended_at is null order by h.id, a.role desc",
            r => new AgentCandidate(r.GetGuid(0), r.GetGuid(1), r.GetString(2), r.TextOrNull(3)), ct);

    /// <summary>
    /// Makes the stored list what the worker found: the items that wait are written (a running one keeps running; a finished one stays <c>done</c> until a NEWER version than the finished one waits; a put back or failed one stays so until the version changes); an item of a read kind that waits no more is
    /// removed unless it runs or ended well in the last hour (its job stays on the list a while). A kind that was not read (<paramref name="appsRead"/> false: the docker app did not answer) keeps its rows as they were.
    /// </summary>
    public static async ValueTask ReplaceAsync(SqlTx tx, IReadOnlyList<UpdateItem> wanted, bool appsRead, DateTimeOffset now, CancellationToken ct)
    {
        foreach (var i in wanted)
            await tx.ExecAsync(
                "insert into update_items (id, kind, host_id, user_id, machine, app, name, from_version, to_version, security, restart, size, system, state, checked_at) values ($1, $2, $3, $4, $5, $6, $7, $8, $9, $10, $11, $12, $13, 'ready', $14) " +
                "on conflict (id) do update set kind = excluded.kind, host_id = excluded.host_id, user_id = excluded.user_id, machine = excluded.machine, app = excluded.app, name = excluded.name, from_version = excluded.from_version, " +
                "security = excluded.security, restart = excluded.restart, size = excluded.size, system = excluded.system, checked_at = excluded.checked_at, " +
                "state = case when update_items.state = 'running' then 'running' when update_items.state = 'done' or update_items.to_version <> excluded.to_version then 'ready' else update_items.state end, " +
                "job_id = case when update_items.state = 'running' then update_items.job_id when update_items.state = 'done' or update_items.to_version <> excluded.to_version then null else update_items.job_id end, " +
                "to_version = case when update_items.state = 'running' then update_items.to_version else excluded.to_version end",
                ct, i.Id, i.Kind, i.MachineId, i.UserId, i.Machine, i.App, i.Name, i.From, i.To, i.Security, i.Restart, i.Size, i.System, now);
        // a finished one stays finished until the list shows a NEWER version than the one the last run installed (a docker app or an agent that still says the old one would else offer it again)
        var finished = await tx.QueryAsync("select distinct on (item_id) item_id, id, to_version from update_jobs where state = 'done' and item_id = any($1) order by item_id, ended_at desc", r => (Item: r.GetString(0), Job: r.GetGuid(1), To: r.GetString(2)), ct,
            (object)wanted.Select(i => i.Id).ToArray());
        foreach (var f in finished)
            if (!UpdateRules.IsNewer(wanted.First(w => w.Id == f.Item).To, f.To))
                await tx.ExecAsync("update update_items set state = 'done', job_id = $2, to_version = $3 where id = $1 and state = 'ready'", ct, f.Item, f.Job, f.To);
        var keep = wanted.Select(i => i.Id).ToArray();
        await tx.ExecAsync(
            "delete from update_items i where not (i.id = any($1)) and (i.kind = 'agent' or $2) and i.state <> 'running' " +
            "and not (i.state = 'done' and exists (select 1 from update_jobs j where j.id = i.job_id and j.ended_at > $3))", ct, keep, appsRead, now - TimeSpan.FromHours(1));
    }

    /// <summary>The name and address of the connected app whose key called, and the name of a person, for the history of the door.</summary>
    public static async ValueTask<(string Name, string Origin)> AppAsync(SqlTx tx, Guid id, CancellationToken ct) =>
        (await tx.QueryAsync("select name, origin from connected_apps where id = $1", r => (r.GetString(0), r.GetString(1)), ct, id)).Cast<(string, string)?>().FirstOrDefault() ?? ("?", "?");

    public static async ValueTask<string> NameOfAsync(SqlTx tx, Guid person, CancellationToken ct) =>
        (await tx.QueryAsync("select name from users where id = $1", r => r.GetString(0), ct, person)).FirstOrDefault() ?? "?";

    // ---- jobs ----

    public const string JobColumns = "id, item_id, kind, remote_id, host_id, user_id, name, to_version, from_version, started_by, state, steps, outcome, started_at, ended_at, noticed, roles, page_url, asks";

    private static UpdateJob ReadJob(NpgsqlDataReader r) => new(r.GetGuid(0), r.GetString(1), r.GetString(2), r.TextOrNull(3), r.IsDBNull(4) ? null : r.GetGuid(4), r.IsDBNull(5) ? null : r.GetGuid(5), r.GetString(6), r.GetString(7), r.TextOrNull(8),
        r.GetGuid(9), r.GetString(10), StepsOf(r.GetString(11)), r.TextOrNull(12), r.Time(13), r.IsDBNull(14) ? null : r.Time(14), r.GetBoolean(15), r.GetFieldValue<string[]>(16), r.TextOrNull(17), r.GetBoolean(18));

    public static async ValueTask<UpdateJob?> FindJobAsync(ISqlRead sql, Guid id, CancellationToken ct) =>
        (await sql.QueryAsync($"select {JobColumns} from update_jobs where id = $1", ReadJob, ct, id)).FirstOrDefault();

    public static async ValueTask<UpdateJob?> FindJobAsync(SqlTx tx, Guid id, CancellationToken ct) =>
        (await tx.QueryAsync($"select {JobColumns} from update_jobs where id = $1", ReadJob, ct, id)).FirstOrDefault();

    public static async ValueTask<List<UpdateJob>> RunningJobsAsync(ISqlRead sql, CancellationToken ct) =>
        await sql.QueryAsync($"select {JobColumns} from update_jobs where state = 'running' order by started_at", ReadJob, ct);

    /// <summary>Starts a job and marks its item running (one statement each, in the caller's transaction).</summary>
    public static async ValueTask AddJobAsync(SqlTx tx, UpdateJob job, CancellationToken ct)
    {
        await tx.ExecAsync($"insert into update_jobs ({JobColumns}) values ($1, $2, $3, $4, $5, $6, $7, $8, $9, $10, $11, $12, $13, $14, $15, $16, $17, $18, $19)", ct,
            job.Id, job.ItemId, job.Kind, job.Remote, job.HostId, job.UserId, job.Name, job.To, job.From, job.StartedBy, job.State, StepsJson(job.Steps), job.Outcome, job.StartedAt, job.EndedAt, job.Noticed, (job.Roles ?? []).ToArray(), job.PageUrl, job.Asks);
        await tx.ExecAsync("update update_items set state = 'running', job_id = $2 where id = $1", ct, job.ItemId, job.Id);
    }

    /// <summary>The order went out: the job keeps the docker app's job or the roles that must come back, and its first steps.</summary>
    public static ValueTask<int> SentAsync(SqlTx tx, Guid id, string? remote, IReadOnlyList<string> roles, IReadOnlyList<UpdateStep> steps, string? pageUrl, CancellationToken ct) =>
        tx.ExecAsync("update update_jobs set remote_id = $2, roles = $3, steps = $4, page_url = $5 where id = $1 and state = 'running'", ct, id, remote, roles.ToArray(), StepsJson(steps), pageUrl);

    /// <summary>The items whose job waits for a person's answer at the docker app, with the page that leads there.</summary>
    public static async ValueTask<List<(string Item, string? Url)>> AskingAsync(ISqlRead sql, CancellationToken ct) =>
        await sql.QueryAsync("select item_id, page_url from update_jobs where state = 'running' and asks", r => (r.GetString(0), r.TextOrNull(1)), ct);

    /// <summary>The order was refused: the job is gone and the item is as it was.</summary>
    public static async ValueTask UndoAsync(SqlTx tx, Guid id, UpdateItem before, CancellationToken ct)
    {
        await tx.ExecAsync("update update_items set state = $3, job_id = $4 where id = $1 and job_id = $2", ct, before.Id, id, before.State, before.JobId);
        await tx.ExecAsync("delete from update_jobs where id = $1", ct, id);
    }

    /// <summary>Keeps what a look at a running job found; when it ended, the job gets its state and time, and the item its state (a job that was left behind by a newer one does not touch the item).</summary>
    public static async ValueTask SaveJobAsync(SqlTx tx, Guid id, UpdateProgress progress, DateTimeOffset now, CancellationToken ct)
    {
        var ended = progress.State != UpdateRules.Running;
        await tx.ExecAsync("update update_jobs set steps = $2, state = $3, outcome = $4, ended_at = case when $5 then $6 else ended_at end, asks = $7 where id = $1 and state = 'running'", ct, id, StepsJson(progress.Steps), progress.State, progress.Outcome, ended, now, progress.Asks);
        if (ended) await tx.ExecAsync("update update_items set state = $2 where job_id = $1 and state = 'running'", ct, id, progress.State);
    }

    // ---- notices ----

    /// <summary>The language the person chose (the setting <c>lang</c>), for the expression that names the person.</summary>
    private static string LangOf(string person) => $"(select s.value #>> '{{}}' from user_settings s where s.user_id = {person} and s.key = 'lang')";

    /// <summary>The items that wait with a version nobody was told of yet: to the machine's owner for an agent, to the owner of the centre for the rest.</summary>
    public static async ValueTask<List<UpdateNotice>> AvailableAsync(ISqlRead sql, CancellationToken ct)
    {
        var person = $"coalesce(i.user_id, ({IssuerOwner.IdSql}))";
        return await sql.QueryAsync($"select {person}, {LangOf(person)}, i.name, i.from_version, i.to_version, i.id from update_items i " +
            $"where i.state = 'ready' and {person} is not null and not exists (select 1 from update_announced a where a.item_id = i.id and a.version = i.to_version) order by i.id",
            r => new UpdateNotice(r.GetGuid(0), r.TextOrNull(1), "available", r.GetString(2), r.TextOrNull(3), r.GetString(4), r.GetString(5), null), ct);
    }

    public static ValueTask<int> MarkAnnouncedAsync(SqlTx tx, string item, string version, DateTimeOffset now, CancellationToken ct) =>
        tx.ExecAsync("insert into update_announced (item_id, version, announced) values ($1, $2, $3) on conflict do nothing", ct, item, version, now);

    /// <summary>The jobs that ended well or were put back and whose person was not told yet: the person who started the job.</summary>
    public static async ValueTask<List<UpdateNotice>> EndedAsync(ISqlRead sql, CancellationToken ct) =>
        await sql.QueryAsync($"select j.started_by, {LangOf("j.started_by")}, j.state, j.name, j.from_version, j.to_version, j.item_id, j.id, not exists (select 1 from users u where u.id = j.started_by) from update_jobs j where j.noticed = false and j.state in ('done', 'put_back') order by j.ended_at",
            r => new UpdateNotice(r.GetGuid(0), r.TextOrNull(1), r.GetString(2), r.GetString(3), r.TextOrNull(4), r.GetString(5), r.GetString(6), r.GetGuid(7), r.GetBoolean(8)), ct);

    public static ValueTask<int> MarkNoticedAsync(SqlTx tx, Guid job, CancellationToken ct) => tx.ExecAsync("update update_jobs set noticed = true where id = $1", ct, job);

    /// <summary>Every stored update notice of JulOS, of all people (the worker's tidying, a system service).</summary>
    public static async ValueTask<List<NoticeRow>> NoticeRowsAsync(SqlTx tx, CancellationToken ct) =>
        await tx.QueryAsync("select id, user_id, kind, key from notifications where app = $1 and kind = any($2)", r => new NoticeRow(r.GetInt64(0), r.GetGuid(1), r.GetString(2), r.TextOrNull(3)), ct,
            JulOSHost.AppIdValue, new[] { UpdateNotices.Available, UpdateNotices.DoneKind, UpdateNotices.PutBackKind });

    /// <summary>The updates that are still offered: item and version. A done one is not.</summary>
    public static async ValueTask<Dictionary<string, string>> OfferedAsync(SqlTx tx, CancellationToken ct) =>
        (await tx.QueryAsync("select id, to_version from update_items where state <> 'done'", r => (Id: r.GetString(0), To: r.GetString(1)), ct)).ToDictionary(x => x.Id, x => x.To, StringComparer.Ordinal);

    /// <summary>The item of each job, by the job's id as earlier notices carry it.</summary>
    public static async ValueTask<Dictionary<string, string>> JobItemsAsync(SqlTx tx, CancellationToken ct) =>
        (await tx.QueryAsync("select id, item_id from update_jobs", r => (Id: r.GetGuid(0).ToString("N"), Item: r.GetString(1)), ct)).ToDictionary(x => x.Id, x => x.Item, StringComparer.Ordinal);

    /// <summary>Forgets what is older than a month (ended jobs and announced versions): the list is a worker's note, not a history.</summary>
    public static async ValueTask SweepAsync(SqlTx tx, DateTimeOffset now, CancellationToken ct)
    {
        var old = now - TimeSpan.FromDays(30);
        await tx.ExecAsync("delete from update_jobs where state <> 'running' and ended_at < $1 and not exists (select 1 from update_items i where i.job_id = update_jobs.id)", ct, old);
        await tx.ExecAsync("delete from update_announced a where a.announced < $1 and not exists (select 1 from update_items i where i.id = a.item_id and i.to_version = a.version)", ct, old);          // a version that still waits is never announced again
    }

    // ---- the steps as JSON ----

    public static string StepsJson(IReadOnlyList<UpdateStep> steps)
    {
        using var ms = new MemoryStream();
        using (var w = new Utf8JsonWriter(ms))
        {
            w.WriteStartArray();
            foreach (var s in steps)
            {
                w.WriteStartObject();
                w.WriteString("key", s.Key); w.WriteString("state", s.State);
                w.WriteStartArray("lines");
                foreach (var l in s.Lines) { w.WriteStartObject(); w.WriteString("key", l.Key); w.WriteString("text", l.Text); w.WriteString("state", l.State); w.WriteEndObject(); }
                w.WriteEndArray();
                if (s.Done is { } d) w.WriteNumber("done", d);
                if (s.Total is { } t) w.WriteNumber("total", t);
                if (s.Unit is { } u) w.WriteString("unit", u);
                if (s.StartedAt is { } a) w.WriteString("startedAt", a.ToString("O"));
                if (s.EndedAt is { } e) w.WriteString("endedAt", e.ToString("O"));
                w.WriteEndObject();
            }
            w.WriteEndArray();
        }
        return System.Text.Encoding.UTF8.GetString(ms.ToArray());
    }

    public static IReadOnlyList<UpdateStep> StepsOf(string json)
    {
        try
        {
            using var doc = JsonDocument.Parse(json);
            string? Str(JsonElement e, string n) => e.TryGetProperty(n, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;
            int? Num(JsonElement e, string n) => e.TryGetProperty(n, out var v) && v.ValueKind == JsonValueKind.Number && v.TryGetInt32(out var x) ? x : null;
            DateTimeOffset? Time(JsonElement e, string n) => Str(e, n) is { } t && DateTimeOffset.TryParse(t, null, System.Globalization.DateTimeStyles.RoundtripKind, out var x) ? x : null;
            return [.. doc.RootElement.EnumerateArray().Select(s => new UpdateStep(Str(s, "key") ?? "", Str(s, "state") ?? UpdateSteps.Wait,
                [.. s.TryGetProperty("lines", out var ls) && ls.ValueKind == JsonValueKind.Array ? ls.EnumerateArray().Select(l => new UpdateLine(Str(l, "key") ?? "", Str(l, "text") ?? "", Str(l, "state") ?? UpdateSteps.Wait)) : []],
                Num(s, "done"), Num(s, "total"), Str(s, "unit"), Time(s, "startedAt"), Time(s, "endedAt")))];
        }
        catch (Exception e) when (e is JsonException or InvalidOperationException) { return []; }
    }
}

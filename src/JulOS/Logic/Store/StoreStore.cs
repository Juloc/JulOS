using System.Text.Json;
using Base.Accounts;
using Base.Data;
using Npgsql;

namespace JulOS.Store;

/// <summary>
/// The installs the store started (table <c>store_installs</c>, decisions 37 to 40). Every method works inside the transaction of its service or of the worker's own, never opens one (SVC-01). A row says what the owner confirmed and what the docker app's job last said;
/// it holds no code, no key and no password. The steps are kept as JSON (the docker app's own words: a key and a state), read back as <see cref="DockerStep"/>.
/// </summary>
public static class StoreStore
{
    public const string Columns = "id, kind, app, label, host, origin, reach, protected, state, outcome, address, address_state, question, answer_href, steps::text, warnings, started_at, finished_at, rights, kept, version, was_version, percent, reason_de, reason_en";

    public static InstallRow Read(NpgsqlDataReader r) => new(r.GetGuid(0), r.GetString(1), r.GetString(2), r.GetString(3), r.TextOrNull(4), r.TextOrNull(5), r.TextOrNull(6), r.GetBoolean(7), r.GetString(8), r.TextOrNull(9), r.TextOrNull(10), r.TextOrNull(11),
        r.TextOrNull(12), r.TextOrNull(13), StepsOf(r.GetString(14)), r.GetFieldValue<string[]>(15), r.Time(16), r.IsDBNull(17) ? null : r.Time(17), r.GetFieldValue<string[]>(18), r.GetFieldValue<string[]>(19), r.TextOrNull(20), r.TextOrNull(21), r.IsDBNull(22) ? null : r.GetInt32(22), r.IsDBNull(23) && r.IsDBNull(24) ? null : new AppSummary(r.TextOrNull(23), r.TextOrNull(24)));

    public static IReadOnlyList<DockerStep> StepsOf(string json)
    {
        try
        {
            using var doc = JsonDocument.Parse(json);
            return [.. doc.RootElement.EnumerateArray().Select(s => new DockerStep(s.GetProperty("key").GetString() ?? "", s.GetProperty("state").GetString() ?? "wait", s.TryGetProperty("detail", out var d) && d.ValueKind == JsonValueKind.String ? d.GetString() : null))];
        }
        catch (Exception e) when (e is JsonException or InvalidOperationException or KeyNotFoundException) { return []; }
    }

    private static string StepsJson(IReadOnlyList<DockerStep> steps)
    {
        using var ms = new MemoryStream();
        using (var w = new Utf8JsonWriter(ms))          // no reflection JSON
        {
            w.WriteStartArray();
            foreach (var s in steps.Take(30)) { w.WriteStartObject(); w.WriteString("key", s.Key); w.WriteString("state", s.State); if (s.Detail is not null) w.WriteString("detail", s.Detail); w.WriteEndObject(); }
            w.WriteEndArray();
        }
        return System.Text.Encoding.UTF8.GetString(ms.ToArray());
    }

    public static async ValueTask<InstallRow?> FindAsync(SqlTx tx, Guid id, CancellationToken ct) =>
        (await tx.QueryAsync($"select {Columns} from store_installs where id = $1", Read, ct, id)).FirstOrDefault();

    /// <summary>Starts a row: the job at the docker app was begun (<paramref name="remoteId"/>), nothing is known of it yet.</summary>
    public static ValueTask<int> AddAsync(SqlTx tx, Guid id, string kind, string app, string label, string? host, string? origin, string? reach, bool isProtected, string remoteId, Guid startedBy, DateTimeOffset now, CancellationToken ct, IReadOnlyList<string>? rights = null, string? version = null, string? wasVersion = null) =>
        tx.ExecAsync("insert into store_installs (id, kind, app, label, host, origin, reach, protected, remote_id, started_by, started_at, rights, version, was_version) values ($1, $2, $3, $4, $5, $6, $7, $8, $9, $10, $11, $12, $13, $14)", ct, id, kind, app, label, host, origin, reach, isProtected, remoteId, startedBy, now, (rights ?? []).ToArray(), version, wasVersion);

    /// <summary>A renew the docker app refused with a reason of its own (<see cref="StoreRules.RenewRefusal"/>): kept as a job that failed at once, so the row, the job's page and the history say why. <paramref name="changes"/> are the lines of <c>own_changes</c>.</summary>
    public static ValueTask<int> RefusedAsync(SqlTx tx, Guid id, string outcome, IReadOnlyList<string> changes, DateTimeOffset now, CancellationToken ct) =>
        tx.ExecAsync("update store_installs set state = 'failed', outcome = $2, kept = $3, finished_at = $4 where id = $1", ct, id, outcome, changes.ToArray(), now);

    /// <summary>Whether a job of this app is running (the docker app allows one at a time; the store does not even ask a second time).</summary>
    public static async ValueTask<bool> RunningAsync(SqlTx tx, string app, CancellationToken ct) =>
        (await tx.QueryAsync("select 1 from store_installs where app = $1 and state = 'running'", r => r.GetInt32(0), ct, app)).Count > 0;

    /// <summary>The origin of the last install of an app here (null: the store never installed it).</summary>
    public static async ValueTask<string?> LastOriginAsync(SqlTx tx, string app, CancellationToken ct) =>
        (await tx.QueryAsync("select origin from store_installs where app = $1 and kind in ('install', 'connect') and origin is not null order by started_at desc limit 1", r => r.GetString(0), ct, app)).FirstOrDefault();

    /// <summary>
    /// The list of the store's page in one statement: the latest row of each app with whether its origin is linked now (a live key). Used as a table: <c>from ({LatestSql}) l</c>. The newest row of an app is the one that tells what is going on with it (a running uninstall after an install).
    /// </summary>
    public const string LatestSql = """
        select distinct on (i.app) i.id, i.app, i.state, i.kind, i.origin, i.outcome,
               coalesce(exists (select 1 from app_links l join connected_apps c on c.id = l.connected_app_id
                                where lower(l.origin) = lower(i.origin) and c.key_hash is not null and c.revoked_at is null), false) as linked
        from store_installs i order by i.app, i.started_at desc
        """;

    /// <summary>The live links that name their app by its id (the id the app gave when it linked, SD-03) and the address of each: how the store knows an app is linked that it did not install itself.</summary>
    public const string LiveLinksSql = """
        select l.app_id, a.origin, a.scopes, a.id, l.by_store from app_links l join connected_apps a on a.id = l.connected_app_id
        where l.app_id is not null and a.key_hash is not null and a.revoked_at is null order by l.linked_at desc
        """;

    /// <summary>
    /// Where an installed app is opened: the origin the owner confirmed at the last install or reinstall that succeeded here (the one the link and the desk's origins also come from, see <c>AppOrigins.StoreSql</c>). Never from a request;
    /// the reader checks it is http or https (<c>ToolRules.OriginOf</c>).
    /// </summary>
    public const string OpenSql = "select distinct on (app) app, origin from store_installs where kind <> 'uninstall' and state = 'done' and origin is not null order by app, started_at desc";

    public const string RecentSql = $"select {Columns} from store_installs order by started_at desc limit 30";

    // ---- the worker ----

    public static readonly TimeSpan GiveUpAfter = TimeSpan.FromHours(3);

    /// <summary>The installs that still run and have a job at the docker app (at most 20, the oldest first).</summary>
    public static ValueTask<List<RunningInstall>> RunningAsync(SqlTx tx, CancellationToken ct) =>
        tx.QueryAsync("select id, remote_id, started_at, kind, app, origin from store_installs where state = 'running' and remote_id is not null order by started_at limit 20", r => new RunningInstall(r.GetGuid(0), r.GetString(1), r.Time(2), r.GetString(3), r.GetString(4), r.TextOrNull(5)), ct);

    /// <summary>Writes what the job last said. An outcome ends the row (<c>done</c> when the app runs, <c>failed</c> otherwise).</summary>
    public static ValueTask<int> SaveJobAsync(SqlTx tx, Guid id, DockerJob job, DateTimeOffset now, CancellationToken ct)
    {
        var ended = job.Outcome is not null;
        var reason = ended && !StoreRules.Succeeded(job.Outcome) ? job.Reason : null;          // a reason belongs to a failure
        return tx.ExecAsync("""
            update store_installs set steps = $2::text::jsonb, warnings = $3, outcome = $4, address = $5, address_state = $6, question = $7, answer_href = $8, polled_at = $9, kept = $12, percent = $13, reason_de = $14, reason_en = $15,
              state = case when $10 then (case when $11 then 'done' else 'failed' end) else state end, finished_at = case when $10 then $9 else finished_at end
            where id = $1 and state = 'running'
            """, ct, id, StepsJson(job.Steps), job.Warnings.ToArray(), job.Outcome, job.Address, job.AddressState, job.Question?.Key, job.AnswerHref, now, ended, StoreRules.Succeeded(job.Outcome), (job.Kept ?? []).ToArray(), (object?)job.Percent ?? DBNull.Value, (object?)reason?.De ?? DBNull.Value, (object?)reason?.En ?? DBNull.Value);
    }

    /// <summary>
    /// Takes the link of THIS app back after its uninstall has succeeded (SD-06), inside the transaction that records the outcome: found by the address of its last install, when the link there is its own (or gave no id), else by the id the app gave when it linked (SD-03); the link of
    /// another app at that address stays. Gives how many links were taken back.
    /// </summary>
    public static async ValueTask<int> RevokeLinksAsync(SqlTx tx, ConnectStore connect, string app, string? origin, CancellationToken ct)
    {
        var linked = await tx.QueryAsync("""
            select a.id from connected_apps a join app_links l on l.connected_app_id = a.id
            where a.key_hash is not null and a.revoked_at is null
              and ((lower(a.origin) = lower($1) and (l.app_id is null or l.app_id = $2)) or ($1 is null and l.app_id = $2))
            """, r => r.GetGuid(0), ct, origin, app);
        foreach (var linkId in linked)
            if (await connect.RevokeByIdAsync(tx, linkId, ct) is { } revoked) await connect.NotifyChangedAsync(tx, revoked, revoked.Scopes, [], ct);
        return linked.Count;
    }

    /// <summary>A job the docker app does not know (restarted, forgotten) or that never ended is over for the store: failed, with the reason as the outcome.</summary>
    public static ValueTask<int> GiveUpAsync(SqlTx tx, Guid id, string outcome, DateTimeOffset now, CancellationToken ct) =>
        tx.ExecAsync("update store_installs set state = 'failed', outcome = $2, finished_at = $3, polled_at = $3 where id = $1 and state = 'running'", ct, id, outcome, now);
}

/// <summary>An install the worker follows: its row, the job at the docker app and when it started.</summary>
public sealed record RunningInstall(Guid Id, string Remote, DateTimeOffset Started, string Kind, string App, string? Origin);

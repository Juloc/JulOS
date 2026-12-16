using Base.Data;
using Npgsql;

namespace JulOS.Errors;

/// <summary>
/// The rows of <c>app_errors</c> (migration 023, decision 133). Every statement names the app (<c>app_id</c>, the id of the app's link: DATA-01); the rows belong to the app, and only the owner of the centre reads or clears them (the services). Runs inside the caller's transaction, opens
/// none (SVC-01). A group is the app's own fingerprint: a new report of it adds its count and moves <c>last_seen</c>, <c>first_seen</c> stays; the versions and the frames come from the newest report.
/// </summary>
public static class ErrorStore
{
    private const string Upsert = """
        insert into app_errors (app_id, fingerprint, kind, type, path, status, source, frames, app_version, base_version, first_seen, last_seen, count)
        values ($1, $2, $3, $4, $5, $6, $7, $8, $9, $10, $11, $12, $13)
        on conflict (app_id, fingerprint) do update set
          count        = app_errors.count + excluded.count,
          first_seen   = least(app_errors.first_seen, excluded.first_seen),
          last_seen    = greatest(app_errors.last_seen, excluded.last_seen),
          frames       = case when excluded.last_seen >= app_errors.last_seen then excluded.frames       else app_errors.frames       end,
          app_version  = case when excluded.last_seen >= app_errors.last_seen then excluded.app_version  else app_errors.app_version  end,
          base_version = case when excluded.last_seen >= app_errors.last_seen then excluded.base_version else app_errors.base_version end
        """;

    /// <summary>The oldest groups of ONE app beyond the most it keeps: the newest <c>last_seen</c> stay (the fingerprint breaks a tie, so the choice is the same every time).</summary>
    private const string Cap = """
        delete from app_errors where app_id = $1 and fingerprint in
          (select fingerprint from app_errors where app_id = $1 order by last_seen desc, fingerprint offset $2)
        """;

    /// <summary>The calls of one app wait for each other here (a lock of the transaction), so two of them cannot both pass the cap of groups.</summary>
    private const string Lock = "select 1 from (select pg_advisory_xact_lock(hashtextextended($1, 0))) x";

    /// <summary>Takes the reports of one app: each is added to its group, then the app is cut to its most groups. Returns how many groups the cap removed.</summary>
    public static async Task<int> TakeAsync(SqlTx tx, Guid appId, IReadOnlyList<ErrorReport> reports, CancellationToken ct)
    {
        await tx.QueryAsync(Lock, r => r.GetInt32(0), ct, "app_errors:" + appId.ToString("N"));
        foreach (var r in reports)
            await tx.ExecAsync(Upsert, ct, appId, r.Fingerprint, r.Kind, r.Type, r.Path, r.Status, r.Source, r.Frames.ToArray(), r.AppVersion, r.BaseVersion, r.FirstTime, r.Time, r.Count);
        return await tx.ExecAsync(Cap, ct, appId, ErrorPaths.MaxGroups);
    }

    /// <summary>The daily sweep: the groups of every app that were not seen since <paramref name="cutoff"/> are deleted. How many.</summary>
    public static ValueTask<int> SweepAsync(SqlTx tx, DateTimeOffset cutoff, CancellationToken ct) =>
        tx.ExecAsync("delete from app_errors where last_seen < $1", ct, cutoff);

    private const string Columns = "fingerprint, kind, type, path, status, source, frames, app_version, base_version, first_seen, last_seen, count";

    private static ErrorGroup Read(NpgsqlDataReader r) => ReadAt(r, 0);

    private static ErrorGroup ReadAt(NpgsqlDataReader r, int o) => new(r.GetString(o), r.GetString(o + 1), r.GetString(o + 2), r.IsDBNull(o + 3) ? null : r.GetString(o + 3), r.IsDBNull(o + 4) ? null : r.GetInt32(o + 4), r.IsDBNull(o + 5) ? null : r.GetString(o + 5),
        r.GetFieldValue<string[]>(o + 6), r.GetString(o + 7), r.GetString(o + 8), r.GetFieldValue<DateTimeOffset>(o + 9), r.GetFieldValue<DateTimeOffset>(o + 10), r.GetInt64(o + 11));

    /// <summary>A page of the groups of one app, newest <c>last_seen</c> first, and how many groups the app has.</summary>
    public static async Task<(IReadOnlyList<ErrorGroup> Groups, int Total)> PageAsync(ISqlRead sql, Guid appId, int skip, int take, CancellationToken ct)
    {
        var batch = sql.Batch();
        var groups = batch.Add($"select {Columns} from app_errors where app_id = $1 order by last_seen desc, fingerprint offset $2 limit $3", Read, appId, skip, take);
        var total = batch.Add("select count(*)::int from app_errors where app_id = $1", r => r.GetInt32(0), appId);
        await batch.RunAsync(ct);
        return (groups.Items, total.Items.Single());
    }

    /// <summary>Deletes one group of an app, or with no fingerprint all of its groups. How many rows went.</summary>
    public static ValueTask<int> ClearAsync(SqlTx tx, Guid appId, string? fingerprint, CancellationToken ct) => fingerprint is null
        ? tx.ExecAsync("delete from app_errors where app_id = $1", ct, appId)
        : tx.ExecAsync("delete from app_errors where app_id = $1 and fingerprint = $2", ct, appId, fingerprint);
    /// <summary>The newest groups of ALL apps (the diagnose page, read only), with the app's name and id, and how many groups there are in all.</summary>
    public static async Task<(IReadOnlyList<(Guid AppId, string AppName, ErrorGroup Group)> Groups, int Total)> NewestAsync(ISqlRead sql, int take, CancellationToken ct)
    {
        var batch = sql.Batch();
        var groups = batch.Add($"select e.app_id, a.name, {string.Join(", ", Columns.Split(", ").Select(x => "e." + x))} from app_errors e join connected_apps a on a.id = e.app_id order by e.last_seen desc, e.fingerprint limit $1",
            r => (r.GetGuid(0), r.GetString(1), ReadAt(r, 2)), take);
        var total = batch.Add("select count(*)::int from app_errors", r => r.GetInt32(0));
        await batch.RunAsync(ct);
        return (groups.Items, total.Items.Single());
    }

    /// <summary>One group of an app with the app's name, or null.</summary>
    public static async Task<(string AppName, ErrorGroup Group)?> OneAsync(ISqlRead sql, Guid appId, string fingerprint, CancellationToken ct)
    {
        var rows = await sql.QueryAsync($"select a.name, {string.Join(", ", Columns.Split(", ").Select(x => "e." + x))} from app_errors e join connected_apps a on a.id = e.app_id where e.app_id = $1 and e.fingerprint = $2",
            r => (r.GetString(0), ReadAt(r, 1)), ct, appId, fingerprint);
        return rows.Count == 0 ? null : rows[0];
    }
}

using Base.Data;
using Npgsql;

namespace JulOS.Import;

/// <summary>
/// Writes the links part of the import (step 4, S5): every live link of the old JulOS as a connected app of the base with NO key (<c>key_hash</c> null: the old key is of a form the base does not accept, the app reconnects once) and its row in <c>app_links</c> with the generation,
/// the sign-in client and the entry at the AI app. Like <see cref="IssuerWriter"/> it takes the connection and the transaction of its caller and never opens or commits one (SVC-01); it runs after the sign-in centre, because a link names its sign-in client. Every row is read back
/// and compared. Nothing is stored for the person who linked it (<c>granted_by</c> null: the old table did not know).
/// </summary>
public static class LinkWriter
{
    public static async Task<List<string>> WriteAsync(NpgsqlConnection conn, NpgsqlTransaction tx, LinkPlan plan, CancellationToken ct)
    {
        var notes = new List<string>();
        if (plan.Links.Count > 0)
        {
            var apps = (long)(await Scalar(conn, tx, "select count(*) from connected_apps", ct))!;
            if (apps > 0) throw new ImportException($"The new JulOS database already has {apps} connected app(s). The import fills an empty one.");
        }
        foreach (var l in plan.Links)
        {
            await conn.ExecAsync(tx, "insert into connected_apps (id, origin, name, return_uri, scopes, key_hash, granted_by, linked_at, revoked_at) values ($1, $2, $3, $4, $5, null, null, $6, null)", ct, l.Id, l.Origin, l.Name, l.ReturnUri, l.Scopes, l.LinkedAt);
            await conn.ExecAsync(tx, "insert into app_links (connected_app_id, oidc_app_id, app_id, origin, installed_by, generation, ai_remote_id, linked_at) values ($1, $2, null, $3, null, $4, $5, $6)", ct, l.Id, l.OidcAppId, l.Origin, l.Generation, l.AiRemoteId, l.LinkedAt);
        }
        await VerifyAsync(conn, tx, plan, ct);

        if (plan.Links.Count > 0)
            notes.Add($"app links: {plan.Links.Count} live link(s) carried WITHOUT their key (the old keys are of a form the base does not accept): each app reconnects once (install code or the consent page); the sign-in of its people keeps working through the sign-in client that was carried");
        foreach (var l in plan.Links.Where(l => l.DroppedScopes.Length > 0))
            notes.Add($"app link {l.Origin}: the rights {string.Join(", ", l.DroppedScopes)} have no way in the new JulOS and were left out");
        if (plan.SkippedRevoked > 0) notes.Add($"app links: {plan.SkippedRevoked} ended link(s) were left out");
        if (plan.UnlinkedKeys > 0) notes.Add($"ai_apps: {plan.UnlinkedKeys} key(s) of apps that have no link were left out (their keys cannot be carried; connect the app again)");
        if (plan.NotifyChoices > 0) notes.Add($"app_notify_choice: {plan.NotifyChoices} row(s) are not carried yet (the choice of where an app's notices come from has no table in the new JulOS before step 5); it stays in the backup");
        if (plan.Links.Any(l => l.AiRemoteId is not null)) notes.Add("app links: the entries at the AI app are kept by id; connect the AI app (setting tools.ai_origin and the connection) so that an unlink can remove them, and connect the docker app (store.dockerapp_origin) for the store");
        return notes;
    }

    private static async Task VerifyAsync(NpgsqlConnection conn, NpgsqlTransaction tx, LinkPlan plan, CancellationToken ct)
    {
        var count = (long)(await Scalar(conn, tx, "select count(*) from app_links", ct))!;
        if (count != plan.Links.Count) throw new ImportException($"app_links: {plan.Links.Count} planned, {count} in the new database after the write.");
        var written = new Dictionary<Guid, (string Origin, long Generation, Guid? Oidc, Guid? Remote, string[] Scopes, bool HasKey)>();
        await using (var cmd = conn.Cmd(tx, "select a.id, a.origin, l.generation, l.oidc_app_id, l.ai_remote_id, a.scopes, a.key_hash is not null from connected_apps a join app_links l on l.connected_app_id = a.id"))
        await using (var r = await cmd.ExecuteReaderAsync(ct))
            while (await r.ReadAsync(ct)) written[r.GetGuid(0)] = (r.GetString(1), r.GetInt64(2), r.IsDBNull(3) ? null : r.GetGuid(3), r.IsDBNull(4) ? null : r.GetGuid(4), r.GetFieldValue<string[]>(5), r.GetBoolean(6));
        foreach (var l in plan.Links)
            if (!written.TryGetValue(l.Id, out var w) || w.Origin != l.Origin || w.Generation != l.Generation || w.Oidc != l.OidcAppId || w.Remote != l.AiRemoteId || !w.Scopes.SequenceEqual(l.Scopes) || w.HasKey)
                throw new ImportException($"The app link {l.Id} differs from the plan after it was written.");
    }

    private static async Task<object?> Scalar(NpgsqlConnection conn, NpgsqlTransaction tx, string sql, CancellationToken ct)
    {
        await using var cmd = conn.Cmd(tx, sql);
        return await cmd.ExecuteScalarAsync(ct);
    }
}

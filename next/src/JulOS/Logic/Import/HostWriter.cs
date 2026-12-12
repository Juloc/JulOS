using Base.Data;
using Npgsql;

namespace JulOS.Import;

/// <summary>
/// Writes the machines part of the import (step 6a): the hosts with the ids of the old JulOS and the agents with the HASH of their token as it was, so an installed agent connects to the new JulOS unchanged. Like <see cref="LinkWriter"/> it takes the connection and the transaction of its
/// caller and never opens or commits one (SVC-01); it runs after the people. What the old table did not keep (the capabilities an agent said, the actions it allows) stays empty until the agent says hello again. Every row is read back and compared, the hash included.
/// </summary>
public static class HostWriter
{
    public static async Task<List<string>> WriteAsync(NpgsqlConnection conn, NpgsqlTransaction tx, HostPlan plan, CancellationToken ct)
    {
        var notes = new List<string>();
        if (plan.Hosts.Count > 0 && (long)(await Scalar(conn, tx, "select count(*) from hosts", ct))! > 0) throw new ImportException("The new JulOS database already has machines. The import fills an empty one.");
        foreach (var h in plan.Hosts)
            await conn.ExecAsync(tx, "insert into hosts (id, user_id, name, hostname, os, created_at) values ($1, $2, $3, $4, $5, $6)", ct, h.Id, h.UserId, h.Name, h.Hostname, h.Os, h.CreatedAt);
        foreach (var a in plan.Agents)
            await conn.ExecAsync(tx, "insert into agents (host_id, user_id, token_hash, created_at, last_seen, version, platform, auto_update, control, role, legacy) values ($1, $2, $3, $4, $5, $6, $7, $8, $9, case when coalesce($7, '') like '%-host' or $7 is null then 'host' else 'desktop' end, true)", ct,
                a.HostId, a.UserId, a.TokenHash, a.CreatedAt, a.LastSeen, a.Version, a.Platform, a.AutoUpdate, a.Control);
        await VerifyAsync(conn, tx, plan, ct);

        if (plan.Agents.Count > 0)
            notes.Add($"machines: {plan.Agents.Count} agent(s) carried with the hash of their token as it was: an installed agent connects to the new JulOS unchanged (the same address paths, the same protocol); what an agent can do is known again at its next hello");
        if (plan.OpenCodes > 0) notes.Add($"agent_codes: {plan.OpenCodes} open enrolment code(s) are not carried (they last ten minutes); make a new one at the machine's page");
        if (plan.Connections > 0) notes.Add($"connections: {plan.Connections} saved connection(s) (remote desktop, terminal) and the per-host logins are NOT carried into tables of JulOS: the apps that take over the machines' work import them into the vault; they stay in the backup copy of the old database until then");
        return notes;
    }

    private static async Task VerifyAsync(NpgsqlConnection conn, NpgsqlTransaction tx, HostPlan plan, CancellationToken ct)
    {
        var hosts = (long)(await Scalar(conn, tx, "select count(*) from hosts", ct))!;
        if (hosts != plan.Hosts.Count) throw new ImportException($"hosts: {plan.Hosts.Count} planned, {hosts} in the new database after the write.");
        var agents = (long)(await Scalar(conn, tx, "select count(*) from agents", ct))!;
        if (agents != plan.Agents.Count) throw new ImportException($"agents: {plan.Agents.Count} planned, {agents} in the new database after the write.");
        var written = new Dictionary<Guid, (string Hash, Guid User, string? Version, bool Auto, string Control)>();
        await using (var cmd = conn.Cmd(tx, "select host_id, token_hash, user_id, version, auto_update, control from agents"))
        await using (var r = await cmd.ExecuteReaderAsync(ct))
            while (await r.ReadAsync(ct)) written[r.GetGuid(0)] = (r.GetString(1), r.GetGuid(2), r.IsDBNull(3) ? null : r.GetString(3), r.GetBoolean(4), r.GetString(5));
        foreach (var a in plan.Agents)
            if (!written.TryGetValue(a.HostId, out var w) || w.Hash != a.TokenHash || w.User != a.UserId || w.Version != a.Version || w.Auto != a.AutoUpdate || w.Control != a.Control)
                throw new ImportException($"The agent of machine {a.HostId} differs from the plan after it was written.");
    }

    private static async Task<object?> Scalar(NpgsqlConnection conn, NpgsqlTransaction tx, string sql, CancellationToken ct)
    {
        await using var cmd = conn.Cmd(tx, sql);
        return await cmd.ExecuteScalarAsync(ct);
    }
}

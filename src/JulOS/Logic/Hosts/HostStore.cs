using Base.Data;
using Npgsql;

namespace JulOS.Hosts;

/// <summary>
/// The statements of the machines part. Every one names the person (DATA-03): a host is found by its id AND its owner, so a person who knows the id of somebody else's host gets nothing. The agent's own doors are the one exception, and there the proof is the
/// token's hash or the code's hash, never an id. Writes take a transaction (they never open one, SVC-01).
/// </summary>
public static class HostStore
{
    public static readonly TimeSpan CodeLifetime = TimeSpan.FromMinutes(10);

    private const string Select =
        "select h.id, h.name, h.hostname, h.os, h.created_at, a.host_id, a.user_id, a.created_at, a.last_seen, a.version, a.platform, a.caps, a.allow, a.auto_update, a.control, a.role, a.legacy " +
        "from hosts h left join agents a on a.host_id = h.id ";

    /// <summary>The host role comes first ("host" sorts after "desktop", so descending).</summary>
    private const string Order = "order by h.created_at, h.id, a.role desc";

    private static (HostRow Host, AgentRow? Agent) ReadHost(NpgsqlDataReader r) => (new HostRow(r.GetGuid(0), r.GetString(1), r.IsDBNull(2) ? null : r.GetString(2), r.IsDBNull(3) ? null : r.GetString(3), r.GetFieldValue<DateTimeOffset>(4), []),
        r.IsDBNull(5) ? null : new AgentRow(r.GetGuid(5), r.GetGuid(6), r.GetFieldValue<DateTimeOffset>(7), r.IsDBNull(8) ? null : r.GetFieldValue<DateTimeOffset>(8), r.IsDBNull(9) ? null : r.GetString(9), r.IsDBNull(10) ? null : r.GetString(10),
            r.GetFieldValue<string[]>(11), r.GetFieldValue<string[]>(12), r.GetBoolean(13), r.GetString(14), r.GetString(15), r.GetBoolean(16)));

    /// <summary>One row per agent (a host without one has one row with none) becomes one host with its agents.</summary>
    private static List<HostRow> Group(List<(HostRow Host, AgentRow? Agent)> rows) =>
        [.. rows.GroupBy(x => x.Host.Id).Select(g => g.First().Host with { Agents = [.. g.Where(x => x.Agent is not null).Select(x => x.Agent!)] })];

    public static async ValueTask<List<HostRow>> ListAsync(SqlScope sql, Guid user, CancellationToken ct) =>
        Group(await sql.QueryAsync(Select + "where h.user_id = $1 " + Order, ReadHost, ct, user));

    public static async ValueTask<HostRow?> GetAsync(SqlScope sql, Guid user, Guid id, CancellationToken ct) =>
        Group(await sql.QueryAsync(Select + "where h.user_id = $1 and h.id = $2 " + Order, ReadHost, ct, user, id)).FirstOrDefault();

    public static async ValueTask<HostRow?> GetAsync(SqlTx tx, Guid user, Guid id, CancellationToken ct) =>
        Group(await tx.QueryAsync(Select + "where h.user_id = $1 and h.id = $2 " + Order, ReadHost, ct, user, id)).FirstOrDefault();

    /// <summary>The agent of a token; null when unknown or when its person is blocked (a blocked person's agents stay out until the person is active again). The token's hash is the only thing compared; the row's owner is the person the link then belongs to, its role the place it takes.</summary>
    public static async ValueTask<AgentRow?> FindByTokenAsync(SqlScope sql, string token, CancellationToken ct) =>
        (await sql.QueryAsync("select a.host_id, a.user_id, a.created_at, a.last_seen, a.version, a.platform, a.caps, a.allow, a.auto_update, a.control, a.role, a.legacy from agents a join users u on u.id = a.user_id and u.state = 'active' and u.hub_ended_at is null where a.token_hash = $1",
            r => new AgentRow(r.GetGuid(0), r.GetGuid(1), r.GetFieldValue<DateTimeOffset>(2), r.IsDBNull(3) ? null : r.GetFieldValue<DateTimeOffset>(3), r.IsDBNull(4) ? null : r.GetString(4), r.IsDBNull(5) ? null : r.GetString(5),
                r.GetFieldValue<string[]>(6), r.GetFieldValue<string[]>(7), r.GetBoolean(8), r.GetString(9), r.GetString(10), r.GetBoolean(11)), ct, AgentCredentials.HashToken(token))).FirstOrDefault();

    /// <summary>Takes the person's lock so two adds, or an add and a delete, cannot both pass the cap of <see cref="HostRules.MaxPerPerson"/>.</summary>
    private static ValueTask<int> Lock(SqlTx tx, Guid user, CancellationToken ct) =>
        tx.ExecAsync("select pg_advisory_xact_lock(hashtextextended($1::text, 0))", ct, "hosts:" + user.ToString("N"));

    /// <summary>Adds a host at the end of the list; null when the person has as many as they may.</summary>
    public static async ValueTask<Guid?> AddAsync(SqlTx tx, Guid user, string name, CancellationToken ct)
    {
        await Lock(tx, user, ct);
        var count = (await tx.QueryAsync("select count(*) from hosts where user_id = $1", r => r.GetInt64(0), ct, user))[0];
        if (count >= HostRules.MaxPerPerson) return null;
        return (await tx.QueryAsync("insert into hosts (user_id, name) values ($1, $2) returning id", r => r.GetGuid(0), ct, user, name))[0];
    }

    public static async ValueTask<bool> RenameAsync(SqlTx tx, Guid user, Guid id, string name, CancellationToken ct) =>
        await tx.ExecAsync("update hosts set name = $3 where user_id = $1 and id = $2", ct, user, id, name) == 1;

    /// <summary>Deletes the host with its agent and its open codes (the foreign keys). The caller closes the open link.</summary>
    public static async ValueTask<bool> DeleteAsync(SqlTx tx, Guid user, Guid id, CancellationToken ct) =>
        await tx.ExecAsync("delete from hosts where user_id = $1 and id = $2", ct, user, id) == 1;

    /// <summary>
    /// New enrolment codes for a host of the person, one per role named (an earlier open code of the host and every expired one are gone). False when the host is not theirs or a role is none. A code gives the token of its role only.
    /// </summary>
    public static async ValueTask<bool> NewCodesAsync(SqlTx tx, Guid user, Guid host, IReadOnlyList<(string Role, string Hash)> codes, DateTimeOffset now, CancellationToken ct)
    {
        if (codes.Count == 0 || codes.Any(c => !AgentRoute.IsRole(c.Role))) return false;
        if ((await tx.QueryAsync("select 1 from hosts where id = $1 and user_id = $2", r => r.GetInt32(0), ct, host, user)).Count == 0) return false;
        await tx.ExecAsync("delete from agent_codes where user_id = $1 and (host_id = $2 or expires_at < $3)", ct, user, host, now);
        foreach (var (role, hash) in codes)
            await tx.ExecAsync("insert into agent_codes (code_hash, host_id, user_id, expires_at, role) values ($1, $2, $3, $4, $5)", ct, hash, host, user, now + CodeLifetime, role);
        return true;
    }

    /// <summary>
    /// Exchanges a valid code (once) for a token: the code row is deleted in the statement that reads it, so two tries with one code cannot both win. The agent of that role already enrolled at the host is replaced; the agent of the other role is not touched.
    /// What the agent says about itself fills the host's display values. Null for an unknown or expired code.
    /// </summary>
    public static async ValueTask<(string Token, Guid HostId, Guid UserId, string Role)?> RedeemAsync(SqlTx tx, string code, AgentInfo info, DateTimeOffset now, CancellationToken ct)
    {
        var row = (await tx.QueryAsync("delete from agent_codes where code_hash = $1 and expires_at > $2 returning host_id, user_id, role", r => (Host: r.GetGuid(0), User: r.GetGuid(1), Role: r.GetString(2)), ct, AgentCredentials.HashCode(code), now))
            .Cast<(Guid Host, Guid User, string Role)?>().FirstOrDefault();
        if (row is not { } c) return null;
        var token = AgentCredentials.NewToken();
        await tx.ExecAsync(
            "insert into agents (host_id, user_id, token_hash, created_at, last_seen, version, platform, caps, role) values ($1, $2, $3, $4, $4, $5, $6, '{}', $7) " +
            "on conflict (host_id, role) do update set token_hash = excluded.token_hash, created_at = excluded.created_at, last_seen = excluded.last_seen, version = excluded.version, platform = excluded.platform, caps = '{}', allow = '{}', legacy = false",
            ct, c.Host, c.User, AgentCredentials.HashToken(token), now, info.Version, info.Platform, c.Role);
        await ShowAsync(tx, c.User, c.Host, info, ct);
        return (token, c.Host, c.User, c.Role);
    }

    /// <summary>What the agent says about itself fills the host's display values (a missing one stays as it was).</summary>
    private static ValueTask<int> ShowAsync(SqlTx tx, Guid user, Guid host, AgentInfo info, CancellationToken ct) =>
        tx.ExecAsync("update hosts set hostname = coalesce($3, hostname), os = coalesce($4, os) where id = $2 and user_id = $1", ct, user, host, info.Hostname, info.Os);

    /// <summary>
    /// The hello of an agent (or the end of its link, with nothing in it): the time of the last message, and what it said (a missing value stays). The statement names the host, its owner AND the role; all three come from the checked token.
    /// </summary>
    public static async ValueTask TouchAsync(SqlTx tx, Guid user, Guid host, string role, AgentInfo info, DateTimeOffset now, CancellationToken ct)
    {
        // the host row first, then the agent row: the order of a host's delete (hosts, then its agents by the cascade), so a hello that meets a delete waits instead of a deadlock (the 500 of AgentLinkTests)
        await ShowAsync(tx, user, host, info, ct);
        await tx.ExecAsync("update agents set last_seen = $3, version = coalesce($4, version), platform = coalesce($5, platform), caps = coalesce($6, caps), allow = coalesce($7, allow) where user_id = $1 and host_id = $2 and role = $8",
            ct, user, host, now, info.Version, info.Platform, info.Caps?.ToArray(), info.Allow?.ToArray(), role);
    }

    /// <summary>Removes the agents of a host, both roles (their tokens are no good from now on) and the host's open codes. False when the person has no such agent.</summary>
    public static async ValueTask<bool> RevokeAgentAsync(SqlTx tx, Guid user, Guid host, CancellationToken ct)
    {
        await tx.ExecAsync("delete from agent_codes where user_id = $1 and host_id = $2", ct, user, host);
        return await tx.ExecAsync("delete from agents where user_id = $1 and host_id = $2", ct, user, host) > 0;
    }

    /// <summary>The switch is one per machine: it is set on the agents of every role.</summary>
    public static async ValueTask<bool> SetAutoUpdateAsync(SqlTx tx, Guid user, Guid host, bool enabled, CancellationToken ct) =>
        await tx.ExecAsync("update agents set auto_update = $3 where user_id = $1 and host_id = $2", ct, user, host, enabled) > 0;
}

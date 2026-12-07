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
        "select h.id, h.name, h.hostname, h.os, h.created_at, a.host_id, a.user_id, a.created_at, a.last_seen, a.version, a.platform, a.caps, a.allow, a.auto_update, a.control " +
        "from hosts h left join agents a on a.host_id = h.id ";

    private static HostRow ReadHost(NpgsqlDataReader r) => new(r.GetGuid(0), r.GetString(1), r.IsDBNull(2) ? null : r.GetString(2), r.IsDBNull(3) ? null : r.GetString(3), r.GetFieldValue<DateTimeOffset>(4),
        r.IsDBNull(5) ? null : new AgentRow(r.GetGuid(5), r.GetGuid(6), r.GetFieldValue<DateTimeOffset>(7), r.IsDBNull(8) ? null : r.GetFieldValue<DateTimeOffset>(8), r.IsDBNull(9) ? null : r.GetString(9), r.IsDBNull(10) ? null : r.GetString(10),
            r.GetFieldValue<string[]>(11), r.GetFieldValue<string[]>(12), r.GetBoolean(13), r.GetString(14)));

    public static async ValueTask<List<HostRow>> ListAsync(SqlScope sql, Guid user, CancellationToken ct) =>
        await sql.QueryAsync(Select + "where h.user_id = $1 order by h.created_at, h.id", ReadHost, ct, user);

    public static async ValueTask<HostRow?> GetAsync(SqlScope sql, Guid user, Guid id, CancellationToken ct) =>
        (await sql.QueryAsync(Select + "where h.user_id = $1 and h.id = $2", ReadHost, ct, user, id)).FirstOrDefault();

    public static async ValueTask<HostRow?> GetAsync(SqlTx tx, Guid user, Guid id, CancellationToken ct) =>
        (await tx.QueryAsync(Select + "where h.user_id = $1 and h.id = $2", ReadHost, ct, user, id)).FirstOrDefault();

    /// <summary>The agent of a token, or null (unknown, removed). The token's hash is the only thing compared; the row's owner is the person the link then belongs to.</summary>
    /// <summary>The agent of a token; null when unknown or when its person is blocked (a blocked person's agents stay out until the person is active again).</summary>
    public static async ValueTask<AgentRow?> FindByTokenAsync(SqlScope sql, string token, CancellationToken ct) =>
        (await sql.QueryAsync("select a.host_id, a.user_id, a.created_at, a.last_seen, a.version, a.platform, a.caps, a.allow, a.auto_update, a.control from agents a join users u on u.id = a.user_id and u.state = 'active' where a.token_hash = $1",
            r => new AgentRow(r.GetGuid(0), r.GetGuid(1), r.GetFieldValue<DateTimeOffset>(2), r.IsDBNull(3) ? null : r.GetFieldValue<DateTimeOffset>(3), r.IsDBNull(4) ? null : r.GetString(4), r.IsDBNull(5) ? null : r.GetString(5),
                r.GetFieldValue<string[]>(6), r.GetFieldValue<string[]>(7), r.GetBoolean(8), r.GetString(9)), ct, AgentCredentials.HashToken(token))).FirstOrDefault();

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

    /// <summary>A new enrolment code for a host of the person (an earlier open one and every expired one are gone). False when the host is not theirs.</summary>
    public static async ValueTask<bool> NewCodeAsync(SqlTx tx, Guid user, Guid host, string codeHash, DateTimeOffset now, CancellationToken ct)
    {
        if ((await tx.QueryAsync("select 1 from hosts where id = $1 and user_id = $2", r => r.GetInt32(0), ct, host, user)).Count == 0) return false;
        await tx.ExecAsync("delete from agent_codes where user_id = $1 and (host_id = $2 or expires_at < $3)", ct, user, host, now);
        await tx.ExecAsync("insert into agent_codes (code_hash, host_id, user_id, expires_at) values ($1, $2, $3, $4)", ct, codeHash, host, user, now + CodeLifetime);
        return true;
    }

    /// <summary>
    /// Exchanges a valid code (once) for a token: the code row is deleted in the statement that reads it, so two tries with one code cannot both win. An agent already enrolled at that host is replaced. What the agent says about itself fills the host's display values.
    /// Null for an unknown or expired code.
    /// </summary>
    public static async ValueTask<(string Token, Guid HostId, Guid UserId)?> RedeemAsync(SqlTx tx, string code, AgentInfo info, DateTimeOffset now, CancellationToken ct)
    {
        var row = (await tx.QueryAsync("delete from agent_codes where code_hash = $1 and expires_at > $2 returning host_id, user_id", r => (Host: r.GetGuid(0), User: r.GetGuid(1)), ct, AgentCredentials.HashCode(code), now))
            .Cast<(Guid Host, Guid User)?>().FirstOrDefault();
        if (row is not { } c) return null;
        var token = AgentCredentials.NewToken();
        await tx.ExecAsync(
            "insert into agents (host_id, user_id, token_hash, created_at, last_seen, version, platform, caps) values ($1, $2, $3, $4, $4, $5, $6, '{}') " +
            "on conflict (host_id) do update set token_hash = excluded.token_hash, created_at = excluded.created_at, last_seen = excluded.last_seen, version = excluded.version, platform = excluded.platform, caps = '{}', allow = '{}'",
            ct, c.Host, c.User, AgentCredentials.HashToken(token), now, info.Version, info.Platform);
        await ShowAsync(tx, c.User, c.Host, info, ct);
        return (token, c.Host, c.User);
    }

    /// <summary>What the agent says about itself fills the host's display values (a missing one stays as it was).</summary>
    private static ValueTask<int> ShowAsync(SqlTx tx, Guid user, Guid host, AgentInfo info, CancellationToken ct) =>
        tx.ExecAsync("update hosts set hostname = coalesce($3, hostname), os = coalesce($4, os) where id = $2 and user_id = $1", ct, user, host, info.Hostname, info.Os);

    /// <summary>
    /// The hello of an agent (or the end of its link, with nothing in it): the time of the last message, and what it said (a missing value stays). The statement names the host AND its owner; both come from the checked token.
    /// </summary>
    public static async ValueTask TouchAsync(SqlTx tx, Guid user, Guid host, AgentInfo info, DateTimeOffset now, CancellationToken ct)
    {
        await tx.ExecAsync("update agents set last_seen = $3, version = coalesce($4, version), platform = coalesce($5, platform), caps = coalesce($6, caps), allow = coalesce($7, allow) where user_id = $1 and host_id = $2",
            ct, user, host, now, info.Version, info.Platform, info.Caps?.ToArray(), info.Allow?.ToArray());
        await ShowAsync(tx, user, host, info, ct);
    }

    /// <summary>Removes the agent of a host (its token is no good from now on) and the host's open codes. False when the person has no such agent.</summary>
    public static async ValueTask<bool> RevokeAgentAsync(SqlTx tx, Guid user, Guid host, CancellationToken ct)
    {
        await tx.ExecAsync("delete from agent_codes where user_id = $1 and host_id = $2", ct, user, host);
        return await tx.ExecAsync("delete from agents where user_id = $1 and host_id = $2", ct, user, host) == 1;
    }

    public static async ValueTask<bool> SetAutoUpdateAsync(SqlTx tx, Guid user, Guid host, bool enabled, CancellationToken ct) =>
        await tx.ExecAsync("update agents set auto_update = $3 where user_id = $1 and host_id = $2", ct, user, host, enabled) == 1;
}

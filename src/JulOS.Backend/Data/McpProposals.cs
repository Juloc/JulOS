using JulOS.Backend.Logic;
using Npgsql;

namespace JulOS.Backend.Data;

/// <summary>Ein Vorschlag eines Agenten (Tabelle mcp_proposals). State: waiting, approved, denied, running, ok, failed, expired, cancelled. Reason ist Text des Agenten.</summary>
public sealed record McpProposal(Guid Id, Guid UserId, Guid? ClientId, string ClientName, Guid HostId, string HostName, string Action, string? Target, string? TargetName, int? Lines, string? Reason,
    string State, string? Job, string? ResultCode, DateTimeOffset CreatedAt, DateTimeOffset? DecidedAt, DateTimeOffset ExpiresAt);

/// <summary>
/// Die Vorschlaege der Zugaenge fuer KI-Agenten (docs/MCP-PHASE2.md). Jeder Benutzer sieht nur seine eigenen; es bleiben die letzten <see cref="McpRules.KeepProposals"/>.
/// Jeder Zustandswechsel ist bedingt (nur von einem bestimmten Zustand aus), damit ein doppelter Tipp oder ein Ablauf zur gleichen Zeit nichts doppelt tut.
/// </summary>
public sealed class McpProposalStore(NpgsqlDataSource db, TimeProvider time)
{
    private const string Columns = "id, user_id, client_id, client_name, host_id, host_name, action, target, target_name, lines, reason, state, job, result_code, created_at, decided_at, expires_at";

    private static McpProposal Read(NpgsqlDataReader r) => new(r.GetGuid(0), r.GetGuid(1), r.IsDBNull(2) ? null : r.GetGuid(2), r.GetString(3), r.GetGuid(4), r.GetString(5), r.GetString(6),
        r.IsDBNull(7) ? null : r.GetString(7), r.IsDBNull(8) ? null : r.GetString(8), r.IsDBNull(9) ? null : r.GetInt32(9), r.IsDBNull(10) ? null : r.GetString(10), r.GetString(11),
        r.IsDBNull(12) ? null : r.GetString(12), r.IsDBNull(13) ? null : r.GetString(13), r.GetFieldValue<DateTimeOffset>(14), r.IsDBNull(15) ? null : r.GetFieldValue<DateTimeOffset>(15), r.GetFieldValue<DateTimeOffset>(16));

    /// <summary>Legt einen wartenden Vorschlag an (24 Stunden gueltig); null, wenn der Zugang schon 5 oder der Benutzer schon 20 wartende hat. Die Grenzen werden im selben Befehl geprueft.</summary>
    public async Task<Guid?> AddAsync(Guid userId, Guid clientId, string clientName, Guid hostId, string hostName, string action, string? target, string? targetName, int? lines, string? reason, CancellationToken ct = default)
    {
        var now = time.GetUtcNow();
        await using var conn = await db.OpenConnectionAsync(ct);
        Guid id;
        await using (var ins = conn.Cmd(null, """
            insert into mcp_proposals (user_id, client_id, client_name, host_id, host_name, action, target, target_name, lines, reason, state, created_at, expires_at)
            select $1, $2, $3, $4, $5, $6, $7, $8, $9, $10, 'waiting', $11, $12
            where (select count(*) from mcp_proposals where client_id = $2 and state = 'waiting' and expires_at > $11) < $13
              and (select count(*) from mcp_proposals where user_id = $1 and state = 'waiting' and expires_at > $11) < $14
            returning id
            """, userId, clientId, Cut(clientName, 60)!, hostId, Cut(hostName, 80)!, action, target, Cut(targetName, 120), lines, reason, now, now + McpRules.ProposalLifetime, McpRules.MaxWaitingPerClient, McpRules.MaxWaitingPerUser))
        {
            if (await ins.ExecuteScalarAsync(ct) is not Guid g) return null;
            id = g;
        }
        await using var prune = conn.Cmd(null, "delete from mcp_proposals where user_id = $1 and id not in (select id from mcp_proposals where user_id = $1 order by created_at desc limit $2)", userId, McpRules.KeepProposals);
        await prune.ExecuteNonQueryAsync(ct);
        return id;
    }

    private static string? Cut(string? s, int max) => s is null ? null : s.Length <= max ? s : s[..max];

    public async Task<McpProposal?> GetAsync(Guid userId, Guid id, CancellationToken ct = default)
    {
        await using var cmd = db.Cmd($"select {Columns} from mcp_proposals where id = $1 and user_id = $2", id, userId);
        await using var r = await cmd.ExecuteReaderAsync(ct);
        return await r.ReadAsync(ct) ? Read(r) : null;
    }

    /// <summary>Der Vorschlag, wenn er diesem Zugang gehoert; ein Vorschlag eines anderen Zugangs ist "nicht da".</summary>
    public async Task<McpProposal?> GetForClientAsync(Guid clientId, Guid id, CancellationToken ct = default)
    {
        await using var cmd = db.Cmd($"select {Columns} from mcp_proposals where id = $1 and client_id = $2", id, clientId);
        await using var r = await cmd.ExecuteReaderAsync(ct);
        return await r.ReadAsync(ct) ? Read(r) : null;
    }

    /// <summary>Die Vorschlaege des Benutzers, neueste zuerst. open: nur wartende (und noch nicht abgelaufene); sonst nur entschiedene (alles ausser wartend).</summary>
    public async Task<IReadOnlyList<McpProposal>> ListAsync(Guid userId, bool open, int limit, CancellationToken ct = default)
    {
        await using var cmd = db.Cmd($"select {Columns} from mcp_proposals where user_id = $1 and (state = 'waiting') = $2 order by created_at desc limit $3", userId, open, Math.Clamp(limit, 1, 100));
        await using var r = await cmd.ExecuteReaderAsync(ct);
        var list = new List<McpProposal>();
        while (await r.ReadAsync(ct)) list.Add(Read(r));
        return list;
    }

    /// <summary>Wechselt den Zustand, aber nur von <paramref name="from"/> aus; false, wenn der Vorschlag nicht (mehr) in diesem Zustand war.</summary>
    public async Task<bool> MoveAsync(Guid id, string from, string to, string? job = null, string? resultCode = null, CancellationToken ct = default)
    {
        await using var cmd = db.Cmd("update mcp_proposals set state = $3, job = coalesce($4, job), result_code = coalesce($5, result_code), decided_at = coalesce(decided_at, $6) where id = $1 and state = $2", id, from, to, job, resultCode, time.GetUtcNow());
        return await cmd.ExecuteNonQueryAsync(ct) == 1;
    }

    /// <summary>Entscheidet einen wartenden Vorschlag nur, wenn er noch gilt (nicht abgelaufen). false: nicht wartend oder abgelaufen.</summary>
    public async Task<bool> DecideWaitingAsync(Guid id, string to, string? job, string? resultCode, CancellationToken ct = default)
    {
        var now = time.GetUtcNow();
        await using var cmd = db.Cmd("update mcp_proposals set state = $2, job = $3, result_code = $4, decided_at = $5 where id = $1 and state = 'waiting' and expires_at > $5", id, to, job, resultCode, now);
        return await cmd.ExecuteNonQueryAsync(ct) == 1;
    }

    /// <summary>Wartende Vorschlaege, deren Zeit um ist, werden "expired". Gibt zurueck, wie viele.</summary>
    public async Task<int> ExpireAsync(CancellationToken ct = default)
    {
        var now = time.GetUtcNow();
        await using var cmd = db.Cmd("update mcp_proposals set state = 'expired', decided_at = $1 where state = 'waiting' and expires_at <= $1", now);
        return await cmd.ExecuteNonQueryAsync(ct);
    }

    /// <summary>Alle laufenden Vorschlaege (aller Benutzer), damit der Hintergrundlauf ihr Ende nachtraegt.</summary>
    public async Task<IReadOnlyList<McpProposal>> RunningAsync(CancellationToken ct = default)
    {
        await using var cmd = db.Cmd($"select {Columns} from mcp_proposals where state = 'running'");
        await using var r = await cmd.ExecuteReaderAsync(ct);
        var list = new List<McpProposal>();
        while (await r.ReadAsync(ct)) list.Add(Read(r));
        return list;
    }
}

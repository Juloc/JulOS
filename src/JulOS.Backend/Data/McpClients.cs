using JulOS.Backend.Logic;
using Npgsql;

namespace JulOS.Backend.Data;

/// <summary>
/// Ein Zugang fuer KI-Agenten (Tabelle mcp_clients). Hosts: die Hosts, die er sehen darf, mit ihrer Stufe ("read" oder "propose"); ein Host ohne Eintrag ist fuer ihn nicht da.
/// LogsFree: Hosts, von denen er Logs ohne Nachfrage lesen darf (nur mit "propose").
/// </summary>
public sealed record McpClient(Guid Id, Guid UserId, string Name, string KeyHint, bool Active, DateTimeOffset? ExpiresAt, DateTimeOffset CreatedAt, DateTimeOffset? LastUsedAt, IReadOnlyDictionary<Guid, string> Hosts, IReadOnlySet<Guid>? LogsFree = null)
{
    public bool IsExpired(DateTimeOffset now) => ExpiresAt is { } e && e <= now;

    /// <summary>Darf der Zugang diesen Host lesen? Die Stufen "read" und "propose"; "command" ist gespeichert, wirkt aber noch nicht.</summary>
    public bool CanRead(Guid host) => Hosts.TryGetValue(host, out var level) && level is McpRules.ReadLevel or McpRules.ProposeLevel;

    /// <summary>Darf der Zugang auf diesem Host Aktionen vorschlagen? Nur die Stufe "propose".</summary>
    public bool CanPropose(Guid host) => Hosts.TryGetValue(host, out var level) && level == McpRules.ProposeLevel;

    /// <summary>Hat der Zugang auf mindestens einem Host die Stufe "propose"? Nur dann zeigt tools/list die Werkzeuge zum Vorschlagen.</summary>
    public bool CanProposeAnywhere => Hosts.Values.Any(l => l == McpRules.ProposeLevel);

    public bool CanReadLogsFree(Guid host) => CanPropose(host) && (LogsFree?.Contains(host) ?? false);
}

/// <summary>
/// Die Zugaenge fuer KI-Agenten (docs/MCP.md). Der Schluessel eines Zugangs wird einmal angezeigt und nur als SHA-256 gespeichert; er oeffnet /api/mcp/v1 und sonst nichts.
/// </summary>
public sealed class McpClientStore(NpgsqlDataSource db, TimeProvider time)
{
    private const string Columns = "id, user_id, name, key_hint, active, expires_at, created_at, last_used_at";

    private sealed record Row(Guid Id, Guid UserId, string Name, string KeyHint, bool Active, DateTimeOffset? ExpiresAt, DateTimeOffset CreatedAt, DateTimeOffset? LastUsedAt);

    private static Row ReadRow(NpgsqlDataReader r, int o = 0) => new(r.GetGuid(o), r.GetGuid(o + 1), r.GetString(o + 2), r.GetString(o + 3), r.GetBoolean(o + 4),
        r.IsDBNull(o + 5) ? null : r.GetFieldValue<DateTimeOffset>(o + 5), r.GetFieldValue<DateTimeOffset>(o + 6), r.IsDBNull(o + 7) ? null : r.GetFieldValue<DateTimeOffset>(o + 7));

    private sealed record HostRows(Dictionary<Guid, Dictionary<Guid, string>> Levels, Dictionary<Guid, HashSet<Guid>> LogsFree);

    private async Task<HostRows> HostsAsync(CancellationToken ct)
    {
        await using var cmd = db.Cmd("select client_id, host_id, level, logs_free from mcp_client_hosts");
        await using var r = await cmd.ExecuteReaderAsync(ct);
        var all = new HostRows([], []);
        while (await r.ReadAsync(ct))
        {
            if (!all.Levels.TryGetValue(r.GetGuid(0), out var m)) all.Levels[r.GetGuid(0)] = m = [];
            m[r.GetGuid(1)] = r.GetString(2);
            if (r.GetBoolean(3)) { if (!all.LogsFree.TryGetValue(r.GetGuid(0), out var f)) all.LogsFree[r.GetGuid(0)] = f = []; f.Add(r.GetGuid(1)); }
        }
        return all;
    }

    private static McpClient With(Row r, HostRows hosts) =>
        new(r.Id, r.UserId, r.Name, r.KeyHint, r.Active, r.ExpiresAt, r.CreatedAt, r.LastUsedAt, hosts.Levels.GetValueOrDefault(r.Id) ?? [], hosts.LogsFree.GetValueOrDefault(r.Id) ?? []);

    public async Task<IReadOnlyList<McpClient>> ListAsync(CancellationToken ct = default)
    {
        var rows = new List<Row>();
        await using (var cmd = db.Cmd($"select {Columns} from mcp_clients order by lower(name)"))
        await using (var r = await cmd.ExecuteReaderAsync(ct))
            while (await r.ReadAsync(ct)) rows.Add(ReadRow(r));
        var hosts = await HostsAsync(ct);
        return [.. rows.Select(r => With(r, hosts))];
    }

    public async Task<McpClient?> GetAsync(Guid id, CancellationToken ct = default) => (await ListAsync(ct)).FirstOrDefault(c => c.Id == id);

    /// <summary>Legt einen Zugang mit seinen Hosts an und gibt ihn mit dem Schluessel zurueck (Client ist null, wenn der Name schon vergeben ist).</summary>
    public async Task<(McpClient? Client, string? Key)> CreateAsync(Guid userId, string name, DateTimeOffset? expiresAt, IReadOnlyDictionary<Guid, string> hosts, IReadOnlySet<Guid> logsFree, CancellationToken ct = default)
    {
        var key = McpRules.NewKey();
        await using var conn = await db.OpenConnectionAsync(ct);
        await using var tx = await conn.BeginTransactionAsync(ct);
        try
        {
            Guid id;
            await using (var ins = conn.Cmd(tx, "insert into mcp_clients (user_id, name, key_hash, key_hint, expires_at) values ($1, $2, $3, $4, $5) returning id",
                userId, name.Trim(), AiRules.HashKey(key), AiRules.KeyHint(key), expiresAt))
                id = (Guid)(await ins.ExecuteScalarAsync(ct))!;
            await WriteHostsAsync(conn, tx, id, hosts, logsFree, ct);
            await tx.CommitAsync(ct);
            return (await GetAsync(id, ct), key);
        }
        catch (PostgresException e) when (e.SqlState == PostgresErrorCodes.UniqueViolation) { return (null, null); }
    }

    private static async Task WriteHostsAsync(NpgsqlConnection conn, NpgsqlTransaction tx, Guid id, IReadOnlyDictionary<Guid, string> hosts, IReadOnlySet<Guid> logsFree, CancellationToken ct)
    {
        await using (var del = conn.Cmd(tx, "delete from mcp_client_hosts where client_id = $1", id)) await del.ExecuteNonQueryAsync(ct);
        foreach (var (host, level) in hosts)
            await using (var ins = conn.Cmd(tx, "insert into mcp_client_hosts (client_id, host_id, level, logs_free) values ($1, $2, $3, $4)", id, host, level, logsFree.Contains(host))) await ins.ExecuteNonQueryAsync(ct);
    }

    /// <summary>Aendert Name, Enddatum und Hosts (nicht den Schluessel). Found false: unbekannter Zugang; Conflict: der Name ist schon vergeben.</summary>
    public async Task<(bool Found, bool Conflict)> UpdateAsync(Guid id, string name, DateTimeOffset? expiresAt, IReadOnlyDictionary<Guid, string> hosts, IReadOnlySet<Guid> logsFree, CancellationToken ct = default)
    {
        await using var conn = await db.OpenConnectionAsync(ct);
        await using var tx = await conn.BeginTransactionAsync(ct);
        try
        {
            await using (var upd = conn.Cmd(tx, "update mcp_clients set name = $2, expires_at = $3 where id = $1", id, name.Trim(), expiresAt))
                if (await upd.ExecuteNonQueryAsync(ct) != 1) return (false, false);
            await WriteHostsAsync(conn, tx, id, hosts, logsFree, ct);
            await tx.CommitAsync(ct);
            return (true, false);
        }
        catch (PostgresException e) when (e.SqlState == PostgresErrorCodes.UniqueViolation) { return (false, true); }
    }

    public async Task<bool> SetActiveAsync(Guid id, bool active, CancellationToken ct = default)
    {
        await using var cmd = db.Cmd("update mcp_clients set active = $2 where id = $1", id, active);
        return await cmd.ExecuteNonQueryAsync(ct) == 1;
    }

    /// <summary>Ein neuer Schluessel; der alte gilt sofort nicht mehr.</summary>
    public async Task<string?> RotateKeyAsync(Guid id, CancellationToken ct = default)
    {
        var key = McpRules.NewKey();
        await using var cmd = db.Cmd("update mcp_clients set key_hash = $2, key_hint = $3 where id = $1", id, AiRules.HashKey(key), AiRules.KeyHint(key));
        return await cmd.ExecuteNonQueryAsync(ct) == 1 ? key : null;
    }

    public async Task<bool> DeleteAsync(Guid id, CancellationToken ct = default)
    {
        await using var cmd = db.Cmd("delete from mcp_clients where id = $1", id);
        return await cmd.ExecuteNonQueryAsync(ct) == 1;
    }

    /// <summary>Der Zugang zu einem Schluessel oder null. Es werden alle Hashes verglichen (gleiche Dauer fuer Treffer und Fehlschlag); ein gesperrter oder abgelaufener Zugang ist ebenfalls ein Zugang.</summary>
    public async Task<McpClient?> FindByKeyAsync(string key, CancellationToken ct = default)
    {
        var hash = AiRules.HashKey(key);
        var candidates = new List<(byte[], Row)>();
        await using (var cmd = db.Cmd($"select key_hash, {Columns} from mcp_clients"))
        await using (var r = await cmd.ExecuteReaderAsync(ct))
            while (await r.ReadAsync(ct)) candidates.Add((r.GetFieldValue<byte[]>(0), ReadRow(r, 1)));
        if (AiRules.Match(hash, candidates) is not { } row) return null;
        return With(row, await HostsAsync(ct));
    }

    public async Task TouchAsync(Guid id, CancellationToken ct = default)
    {
        await using var cmd = db.Cmd("update mcp_clients set last_used_at = $2 where id = $1", id, time.GetUtcNow());
        await cmd.ExecuteNonQueryAsync(ct);
    }
}

public sealed record McpCall(long Id, DateTimeOffset At, string Client, string Tool, string? Host, string Result);

/// <summary>
/// Verlauf der Aufrufe der Zugaenge (Tabelle mcp_audit): wer, welches Werkzeug, welcher Host, welches Ergebnis (kurzer Code). Nie ein Inhalt einer Anfrage oder Antwort, nie ein Schluessel.
/// Jeder Benutzer sieht nur seinen eigenen Verlauf; es bleiben die letzten <see cref="Keep"/> Eintraege je Benutzer. Eigene Tabelle: viele Aufrufe eines Agenten sollen die Eintraege des Sicherheitsverlaufs nicht verdraengen.
/// </summary>
public sealed class McpAuditStore(NpgsqlDataSource db, TimeProvider time)
{
    public const int Keep = 2000;

    public async Task AddAsync(Guid userId, string client, string tool, string? host, string result, CancellationToken ct = default)
    {
        await using var conn = await db.OpenConnectionAsync(ct);
        await using (var ins = conn.Cmd(null, "insert into mcp_audit (user_id, at, client_name, tool, host, result) values ($1, $2, $3, $4, $5, $6)", userId, time.GetUtcNow(), Cut(client, 60)!, Cut(tool, 40)!, Cut(host, 80), Cut(result, 60)!))
            await ins.ExecuteNonQueryAsync(ct);
        await using var prune = conn.Cmd(null, "delete from mcp_audit where user_id = $1 and id < coalesce((select min(id) from (select id from mcp_audit where user_id = $1 order by id desc limit $2) k), 0)", userId, Keep);
        await prune.ExecuteNonQueryAsync(ct);
    }

    private static string? Cut(string? s, int max) => s is null ? null : s.Length <= max ? s : s[..max];

    public async Task<IReadOnlyList<McpCall>> ListAsync(Guid userId, int limit, CancellationToken ct = default)
    {
        await using var cmd = db.Cmd("select id, at, client_name, tool, host, result from mcp_audit where user_id = $1 order by id desc limit $2", userId, Math.Clamp(limit, 1, 200));
        await using var r = await cmd.ExecuteReaderAsync(ct);
        var list = new List<McpCall>();
        while (await r.ReadAsync(ct)) list.Add(new McpCall(r.GetInt64(0), r.GetFieldValue<DateTimeOffset>(1), r.GetString(2), r.GetString(3), r.IsDBNull(4) ? null : r.GetString(4), r.GetString(5)));
        return list;
    }
}

/// <summary>Der Schalter fuer den Zugang der KI-Agenten in den Einstellungen der Instanz: an oder aus (aus ist der Anfang).</summary>
public sealed class McpSettings(InstanceSettings settings)
{
    public const string EnabledKey = "mcp.enabled";

    public bool Enabled => settings.GetElement(EnabledKey) is { ValueKind: System.Text.Json.JsonValueKind.True };

    public Task SetEnabledAsync(bool enabled, CancellationToken ct = default) => settings.SetAsync(EnabledKey, enabled ? "true" : "false", ct);
}

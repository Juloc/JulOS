using JulOS.Backend.Logic;
using Npgsql;

namespace JulOS.Backend.Data;

/// <summary>
/// Ein Zugang fuer KI-Agenten (Tabelle mcp_clients): ein KI-Client, den die KI-App bei JulOS meldet (X-Tool-Client), "ueber die KI-App: Name". Er hat keinen eigenen Schluessel; er gehoert zum Schluessel einer App mit dem
/// Recht tools. Hosts: die Hosts, die er sehen darf, mit ihrer Stufe; ein Host ohne Eintrag ist fuer ihn nicht da.
/// </summary>
public sealed record McpClient(Guid Id, Guid UserId, string Name, bool Active, DateTimeOffset CreatedAt, DateTimeOffset? LastUsedAt, IReadOnlyDictionary<Guid, string> Hosts, Guid ViaAppId, string ViaClient,
    string Kind = McpClientKind.Agent, bool Trusted = false, IReadOnlyDictionary<Guid, string>? Apps = null)
{
    /// <summary>The level of this client for one connected app (docs/TOOL-STATEMENTS.md): none (no row), read, or propose.</summary>
    public string AppLevel(Guid linkId) => Apps is not null && Apps.TryGetValue(linkId, out var level) ? level : McpClientKind.LevelNone;

    /// <summary>Darf der Zugang diesen Host lesen? Nur die Stufe "read" zaehlt (Stufe 1); spaetere Stufen sind gespeichert, wirken aber noch nicht.</summary>
    public bool CanRead(Guid host) => Hosts.TryGetValue(host, out var level) && level == McpRules.ReadLevel;
}

/// <summary>The words of a client's kind and of its level for one app. The kind is fixed when JulOS first sees the client, so the AI app cannot turn an outside agent into its assistant later.</summary>
public static class McpClientKind
{
    public const string Agent = "agent", Assistant = "assistant";
    public const string LevelNone = "none", LevelRead = "read", LevelPropose = "propose";
    public static bool IsKind(string? s) => s is Agent or Assistant;
    public static bool IsAppLevel(string? s) => s is LevelNone or LevelRead or LevelPropose;
}

public sealed class McpClientStore(NpgsqlDataSource db, TimeProvider time)
{
    private const string Columns = "id, user_id, name, active, created_at, last_used_at, via_app_id, via_client, kind, trusted";

    private sealed record Row(Guid Id, Guid UserId, string Name, bool Active, DateTimeOffset CreatedAt, DateTimeOffset? LastUsedAt, Guid ViaAppId, string ViaClient, string Kind, bool Trusted);

    private static Row ReadRow(NpgsqlDataReader r, int o = 0) => new(r.GetGuid(o), r.GetGuid(o + 1), r.GetString(o + 2), r.GetBoolean(o + 3), r.GetFieldValue<DateTimeOffset>(o + 4),
        r.IsDBNull(o + 5) ? null : r.GetFieldValue<DateTimeOffset>(o + 5), r.GetGuid(o + 6), r.GetString(o + 7), r.GetString(o + 8), r.GetBoolean(o + 9));

    private async Task<Dictionary<Guid, Dictionary<Guid, string>>> HostsAsync(CancellationToken ct)
    {
        await using var cmd = db.Cmd("select client_id, host_id, level from mcp_client_hosts");
        await using var r = await cmd.ExecuteReaderAsync(ct);
        var all = new Dictionary<Guid, Dictionary<Guid, string>>();
        while (await r.ReadAsync(ct))
        {
            if (!all.TryGetValue(r.GetGuid(0), out var m)) all[r.GetGuid(0)] = m = [];
            m[r.GetGuid(1)] = r.GetString(2);
        }
        return all;
    }

    private async Task<Dictionary<Guid, Dictionary<Guid, string>>> AppsAsync(CancellationToken ct)
    {
        await using var cmd = db.Cmd("select client_id, link_id, level from mcp_client_apps");
        await using var r = await cmd.ExecuteReaderAsync(ct);
        var all = new Dictionary<Guid, Dictionary<Guid, string>>();
        while (await r.ReadAsync(ct))
        {
            if (!all.TryGetValue(r.GetGuid(0), out var m)) all[r.GetGuid(0)] = m = [];
            m[r.GetGuid(1)] = r.GetString(2);
        }
        return all;
    }

    private static McpClient With(Row r, Dictionary<Guid, Dictionary<Guid, string>> hosts, Dictionary<Guid, Dictionary<Guid, string>> apps) =>
        new(r.Id, r.UserId, r.Name, r.Active, r.CreatedAt, r.LastUsedAt, hosts.GetValueOrDefault(r.Id) ?? [], r.ViaAppId, r.ViaClient, r.Kind, r.Trusted, apps.GetValueOrDefault(r.Id) ?? []);

    public async Task<IReadOnlyList<McpClient>> ListAsync(CancellationToken ct = default)
    {
        var rows = new List<Row>();
        await using (var cmd = db.Cmd($"select {Columns} from mcp_clients order by lower(name)"))
        await using (var r = await cmd.ExecuteReaderAsync(ct))
            while (await r.ReadAsync(ct)) rows.Add(ReadRow(r));
        var hosts = await HostsAsync(ct);
        var apps = await AppsAsync(ct);
        return [.. rows.Select(r => With(r, hosts, apps))];
    }

    public async Task<McpClient?> GetAsync(Guid id, CancellationToken ct = default) => (await ListAsync(ct)).FirstOrDefault(c => c.Id == id);

    private static async Task WriteHostsAsync(NpgsqlConnection conn, NpgsqlTransaction tx, Guid id, IReadOnlyDictionary<Guid, string> hosts, CancellationToken ct)
    {
        await using (var del = conn.Cmd(tx, "delete from mcp_client_hosts where client_id = $1", id)) await del.ExecuteNonQueryAsync(ct);
        foreach (var (host, level) in hosts)
            await using (var ins = conn.Cmd(tx, "insert into mcp_client_hosts (client_id, host_id, level) values ($1, $2, $3)", id, host, level)) await ins.ExecuteNonQueryAsync(ct);
    }

    /// <summary>Setzt die Hosts mit ihrer Stufe (nicht den Namen: der kommt von der KI-App). False: unbekannter Zugang.</summary>
    public async Task<bool> SetHostsAsync(Guid id, IReadOnlyDictionary<Guid, string> hosts, CancellationToken ct = default)
    {
        await using var conn = await db.OpenConnectionAsync(ct);
        await using var tx = await conn.BeginTransactionAsync(ct);
        await using (var check = conn.Cmd(tx, "select 1 from mcp_clients where id = $1 for update", id))
            if (await check.ExecuteScalarAsync(ct) is null) return false;
        await WriteHostsAsync(conn, tx, id, hosts, ct);
        await tx.CommitAsync(ct);
        return true;
    }

    public async Task<bool> SetActiveAsync(Guid id, bool active, CancellationToken ct = default)
    {
        await using var cmd = db.Cmd("update mcp_clients set active = $2 where id = $1", id, active);
        return await cmd.ExecuteNonQueryAsync(ct) == 1;
    }

    /// <summary>
    /// Sets the level of a client for one connected app (none removes the row). False: unknown client. Lowering the level is the caller's job to follow up (cancel the waiting and approved requests, <see cref="ToolProposalStore.CancelOpenAsync"/>).
    /// </summary>
    public async Task<bool> SetAppLevelAsync(Guid clientId, Guid linkId, string level, CancellationToken ct = default)
    {
        await using var conn = await db.OpenConnectionAsync(ct);
        await using var tx = await conn.BeginTransactionAsync(ct);
        await using (var check = conn.Cmd(tx, "select 1 from mcp_clients where id = $1 for update", clientId))
            if (await check.ExecuteScalarAsync(ct) is null) return false;
        if (level == McpClientKind.LevelNone)
            await using (var del = conn.Cmd(tx, "delete from mcp_client_apps where client_id = $1 and link_id = $2", clientId, linkId)) await del.ExecuteNonQueryAsync(ct);
        else
            await using (var up = conn.Cmd(tx, "insert into mcp_client_apps (client_id, link_id, level) values ($1, $2, $3) on conflict (client_id, link_id) do update set level = excluded.level", clientId, linkId, level)) await up.ExecuteNonQueryAsync(ct);
        await tx.CommitAsync(ct);
        return true;
    }

    /// <summary>The person's switch "trust this agent". Takes effect at once: the mode of the next statement is decided from the stored value.</summary>
    public async Task<bool> SetTrustedAsync(Guid id, bool trusted, CancellationToken ct = default)
    {
        await using var cmd = db.Cmd("update mcp_clients set trusted = $2 where id = $1", id, trusted);
        return await cmd.ExecuteNonQueryAsync(ct) == 1;
    }

    /// <summary>Der Zugang eines KI-Clients ueber die KI-App (App-Schluessel und Kennung des Clients dort) oder null.</summary>
    public async Task<McpClient?> FindViaAsync(Guid appId, string viaClient, CancellationToken ct = default) =>
        (await ListAsync(ct)).FirstOrDefault(c => c.ViaAppId == appId && c.ViaClient == viaClient);

    /// <summary>
    /// Legt den Zugang eines KI-Clients ueber die KI-App an (ohne Schluessel, ohne Host: Stufe "none" ueberall, bis der Besitzer sie hebt). Der Name ist je Benutzer eindeutig: ist "ueber die KI-App: Name"
    /// vergeben, kommen die ersten Zeichen der Kennung dazu. Gibt den vorhandenen, wenn zwei Aufrufe gleichzeitig kommen.
    /// </summary>
    public async Task<McpClient> CreateViaAsync(Guid userId, Guid appId, string viaClient, string displayName, CancellationToken ct = default, string kind = McpClientKind.Agent)
    {
        var candidates = new[] { displayName, displayName.Length > 50 ? displayName[..50] + " " + viaClient[..Math.Min(8, viaClient.Length)] : displayName + " " + viaClient[..Math.Min(8, viaClient.Length)] };
        foreach (var name in candidates)
        {
            try
            {
                await using var ins = db.Cmd("insert into mcp_clients (user_id, name, via_app_id, via_client, kind) values ($1, $2, $3, $4, $5) returning id", userId, name, appId, viaClient, kind);
                var id = (Guid)(await ins.ExecuteScalarAsync(ct))!;
                return (await GetAsync(id, ct))!;
            }
            catch (PostgresException e) when (e.SqlState == PostgresErrorCodes.UniqueViolation)
            {
                if (await FindViaAsync(appId, viaClient, ct) is { } have) return have;      // der Aufruf eines anderen war schneller
            }
        }
        throw new InvalidOperationException("name_taken");
    }

    /// <summary>Entfernt alle Zugaenge ueber diesen App-Schluessel (Entkoppeln); gibt ihre Kennungen zurueck (fuer das Beenden geteilter Terminals).</summary>
    public async Task<IReadOnlyList<Guid>> DeleteViaAsync(Guid appId, CancellationToken ct = default)
    {
        await using var cmd = db.Cmd("delete from mcp_clients where via_app_id = $1 returning id", appId);
        await using var r = await cmd.ExecuteReaderAsync(ct);
        var ids = new List<Guid>();
        while (await r.ReadAsync(ct)) ids.Add(r.GetGuid(0));
        return ids;
    }

    public async Task<bool> DeleteAsync(Guid id, CancellationToken ct = default)
    {
        await using var cmd = db.Cmd("delete from mcp_clients where id = $1", id);
        return await cmd.ExecuteNonQueryAsync(ct) == 1;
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

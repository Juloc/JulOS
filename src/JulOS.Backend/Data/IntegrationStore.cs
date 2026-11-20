using System.Text.Json;
using JulOS.Backend.Integrations;
using JulOS.Backend.Modules;
using Npgsql;

namespace JulOS.Backend.Data;

/// <summary>
/// Die Integrationen der Instanz (Tabelle integrations, Migration 016) und ihre verschluesselten Zugangsdaten (integration_secrets).
/// Zugangsdaten kommen nur ueber <see cref="GetSecretAsync"/> heraus, nie in die Listen. Alles hier ist reiner Zugriff, die Regeln stehen im <see cref="IntegrationHub"/>.
/// </summary>
public sealed class IntegrationStore(NpgsqlDataSource db)
{
    private const string Columns = "id, kind, name, icon, sort, base_url, level, paused, secret_file, tls_pin, options::text, interval_seconds, timeout_seconds, max_body_kb, "
        + "exists (select 1 from integration_secrets s where s.integration_id = integrations.id and s.purpose = 'read'), "
        + "exists (select 1 from integration_secrets s where s.integration_id = integrations.id and s.purpose = 'control')";

    private static IntegrationRecord Read(NpgsqlDataReader r) => new(r.GetGuid(0), r.GetString(1), r.GetString(2), r.GetString(3), r.GetInt32(4), r.GetString(5),
        ParseLevel(r.GetString(6)), r.GetBoolean(7), r.GetString(8), r.GetString(9), r.GetString(10), r.GetInt32(11), r.GetInt32(12), r.GetInt32(13), r.GetBoolean(14), r.GetBoolean(15));

    // Die Datenbank prueft die Werte (check); ein unbekannter Wert waere ein Fehler von Hand: im Zweifel aus
    private static ModuleMode ParseLevel(string v) => v switch { "read" => ModuleMode.Read, "control" => ModuleMode.Control, _ => ModuleMode.Off };

    public async Task<IReadOnlyList<IntegrationRecord>> ListAsync(CancellationToken ct = default)
    {
        await using var cmd = db.Cmd($"select {Columns} from integrations order by sort, created_at, id");
        await using var r = await cmd.ExecuteReaderAsync(ct);
        var list = new List<IntegrationRecord>();
        while (await r.ReadAsync(ct)) list.Add(Read(r));
        return list;
    }

    public async Task<IntegrationRecord?> GetAsync(Guid id, CancellationToken ct = default)
    {
        await using var cmd = db.Cmd($"select {Columns} from integrations where id = $1", id);
        await using var r = await cmd.ExecuteReaderAsync(ct);
        return await r.ReadAsync(ct) ? Read(r) : null;
    }

    /// <summary>Legt die Zeile einer Art an, wenn es noch keine gibt (Art mit Adresse aus der Umgebung: genau eine Zeile). Gibt die vorhandene oder neue Zeile zurueck. Die Stufe beginnt immer bei off.</summary>
    public async Task<IntegrationRecord> EnsureAsync(string kind, string name, string icon, int intervalSeconds, int maxBodyKb, Guid? userId, CancellationToken ct = default)
    {
        await using (var cmd = db.Cmd(
            "insert into integrations (created_by, kind, name, icon, interval_seconds, max_body_kb, sort) select $1, $2, $3, $4, $5, $6, coalesce((select max(sort) + 1 from integrations), 0) where not exists (select 1 from integrations where kind = $2)",
            userId, kind, name, icon, intervalSeconds, maxBodyKb))
            await cmd.ExecuteNonQueryAsync(ct);
        await using var get = db.Cmd($"select {Columns} from integrations where kind = $1 order by sort, created_at limit 1", kind);
        await using var r = await get.ExecuteReaderAsync(ct);
        await r.ReadAsync(ct);
        return Read(r);
    }

    public async Task<IntegrationRecord?> UpdateAsync(IntegrationRecord n, CancellationToken ct = default)
    {
        await using var cmd = db.Cmd(
            $"update integrations set name = $2, icon = $3, base_url = $4, level = $5, paused = $6, secret_file = $7, tls_pin = $8, options = $9::text::jsonb, interval_seconds = $10, timeout_seconds = $11, max_body_kb = $12 where id = $1 returning {Columns}",
            n.Id, n.Name, n.Icon, n.BaseUrl, IntegrationLevels.Name(n.Level), n.Paused, n.SecretFile, n.TlsPin, n.Options, n.IntervalSeconds, n.TimeoutSeconds, n.MaxBodyKb);
        await using var r = await cmd.ExecuteReaderAsync(ct);
        return await r.ReadAsync(ct) ? Read(r) : null;
    }

    public async Task SetPausedAsync(Guid id, bool paused, CancellationToken ct = default)
    {
        await using var cmd = db.Cmd("update integrations set paused = $2 where id = $1", id, paused);
        await cmd.ExecuteNonQueryAsync(ct);
    }

    /// <summary>Setzt den verschluesselten Zugang einer Art ("read" oder "control"); die Zeile bekommt eine neue Id, <paramref name="secretId"/> muss die sein, mit der verschluesselt wurde.</summary>
    public async Task SetSecretAsync(Guid integrationId, string purpose, Guid secretId, byte[] sealedValue, CancellationToken ct = default)
    {
        await using var cmd = db.Cmd(
            "insert into integration_secrets (id, integration_id, purpose, secret) values ($1, $2, $3, $4) on conflict (integration_id, purpose) do update set id = excluded.id, secret = excluded.secret",
            secretId, integrationId, purpose, sealedValue);
        await cmd.ExecuteNonQueryAsync(ct);
    }

    public async Task RemoveSecretAsync(Guid integrationId, string purpose, CancellationToken ct = default)
    {
        await using var cmd = db.Cmd("delete from integration_secrets where integration_id = $1 and purpose = $2", integrationId, purpose);
        await cmd.ExecuteNonQueryAsync(ct);
    }

    /// <summary>Entfernt alle Zugaenge einer Integration (wenn Adresse oder Pin wechseln, damit ein Geheimnis nie zu einem anderen Ziel geht). Gibt zurueck, ob etwas entfernt wurde.</summary>
    public async Task<bool> ClearSecretsAsync(Guid integrationId, CancellationToken ct = default)
    {
        await using var cmd = db.Cmd("delete from integration_secrets where integration_id = $1", integrationId);
        return await cmd.ExecuteNonQueryAsync(ct) > 0;
    }

    public async Task<(Guid Id, byte[] Sealed)?> GetSecretAsync(Guid integrationId, string purpose, CancellationToken ct = default)
    {
        await using var cmd = db.Cmd("select id, secret from integration_secrets where integration_id = $1 and purpose = $2", integrationId, purpose);
        await using var r = await cmd.ExecuteReaderAsync(ct);
        return await r.ReadAsync(ct) ? (r.GetGuid(0), r.GetFieldValue<byte[]>(1)) : null;
    }
}

/// <summary>Verlauf der Integrationen (Tabelle integration_audit): Aenderungen, Not-Aus, spaeter Schreibaktionen. Es bleiben die letzten 1000 Zeilen.</summary>
public sealed class IntegrationAuditStore(NpgsqlDataSource db)
{
    public const int Keep = 1000, MaxDetail = 200;

    public async Task AddAsync(IntegrationAuditEntry e, CancellationToken ct = default)
    {
        await using (var cmd = db.Cmd("insert into integration_audit (at, user_id, integration_id, kind, action, target, trigger, ok, outcome, detail) values ($1, $2, $3, $4, $5, $6, $7, $8, $9, $10)",
            e.At, e.UserId, e.IntegrationId, e.Kind, e.Action, Clip(e.Target, 80), e.Trigger, e.Ok, Clip(e.Outcome, 40), Clip(e.Detail, MaxDetail)))
            await cmd.ExecuteNonQueryAsync(ct);
        await using var prune = db.Cmd("delete from integration_audit where id <= (select max(id) from integration_audit) - $1", (long)Keep);
        await prune.ExecuteNonQueryAsync(ct);
    }

    /// <param name="integrationId">null: alle Integrationen</param>
    public async Task<IReadOnlyList<IntegrationAuditEntry>> RecentAsync(Guid? integrationId, int count, CancellationToken ct = default)
    {
        await using var cmd = db.Cmd(
            "select a.at, a.user_id, u.name, a.integration_id, a.kind, a.action, a.target, a.trigger, a.ok, a.outcome, a.detail from integration_audit a left join users u on u.id = a.user_id where $1::uuid is null or a.integration_id = $1 order by a.id desc limit $2",
            integrationId, count);
        await using var r = await cmd.ExecuteReaderAsync(ct);
        var list = new List<IntegrationAuditEntry>();
        while (await r.ReadAsync(ct))
            list.Add(new IntegrationAuditEntry(r.GetFieldValue<DateTimeOffset>(0), r.IsDBNull(1) ? null : r.GetGuid(1), r.IsDBNull(2) ? null : r.GetString(2), r.IsDBNull(3) ? null : r.GetGuid(3),
                r.GetString(4), r.GetString(5), r.GetString(6), r.GetString(7), r.GetBoolean(8), r.GetString(9), r.GetString(10)));
        return list;
    }

    /// <summary>Kuerzt auf eine Zeile ohne Zeilenumbrueche; der Verlauf bekommt nie mehr als eine kurze Notiz.</summary>
    public static string Clip(string? s, int max)
    {
        if (string.IsNullOrEmpty(s)) return "";
        var one = s.ReplaceLineEndings(" ").Trim();
        return one.Length <= max ? one : one[..max];
    }
}

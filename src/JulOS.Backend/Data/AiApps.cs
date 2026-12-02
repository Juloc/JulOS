using JulOS.Backend.Logic;
using Npgsql;

namespace JulOS.Backend.Data;

public sealed record AiApp(Guid Id, string Name, string KeyHint, bool Active, DateTimeOffset CreatedAt, DateTimeOffset? LastUsedAt, string[] Scopes);

/// <summary>
/// Die Schluessel der verbundenen Apps der Familie (Tabelle ai_apps, der Name stammt aus der Zeit der KI in JulOS; seit Teil A6 lebt die KI in der KI-App). Der Schluessel einer App wird einmal angezeigt
/// und nur als SHA-256 gespeichert. Er traegt Rechte (signin: Trennen, notify, bindings, tools: das Werkzeug-Tor) und gibt sonst nichts in JulOS frei.
/// </summary>
public sealed class AiAppStore(NpgsqlDataSource db, TimeProvider time)
{
    private const string Columns = "id, name, key_hint, active, created_at, last_used_at, scopes";

    private static AiApp Read(NpgsqlDataReader r, int o = 0) => new(r.GetGuid(o), r.GetString(o + 1), r.GetString(o + 2), r.GetBoolean(o + 3), r.GetFieldValue<DateTimeOffset>(o + 4),
        r.IsDBNull(o + 5) ? null : r.GetFieldValue<DateTimeOffset>(o + 5), r.GetFieldValue<string[]>(o + 6));

    public async Task<IReadOnlyList<AiApp>> ListAsync(CancellationToken ct = default)
    {
        await using var cmd = db.Cmd($"select {Columns} from ai_apps order by lower(name)");
        await using var r = await cmd.ExecuteReaderAsync(ct);
        var list = new List<AiApp>();
        while (await r.ReadAsync(ct)) list.Add(Read(r));
        return list;
    }

    public async Task<AiApp?> GetAsync(Guid id, CancellationToken ct = default)
    {
        await using var cmd = db.Cmd($"select {Columns} from ai_apps where id = $1", id);
        await using var r = await cmd.ExecuteReaderAsync(ct);
        return await r.ReadAsync(ct) ? Read(r) : null;
    }

    /// <summary>Legt den Schluessel einer App an und gibt ihn mit dem Klartext zurueck (Key ist null, wenn der Name schon vergeben ist).</summary>
    public async Task<(AiApp? App, string? Key)> CreateAsync(string name, string[] scopes, CancellationToken ct = default)
    {
        var key = AiRules.NewKey();
        try
        {
            await using var cmd = db.Cmd($"insert into ai_apps (name, key_hash, key_hint, scopes) values ($1, $2, $3, $4) returning {Columns}", name.Trim(), AiRules.HashKey(key), AiRules.KeyHint(key), scopes);
            await using var r = await cmd.ExecuteReaderAsync(ct);
            await r.ReadAsync(ct);
            return (Read(r), key);
        }
        catch (PostgresException e) when (e.SqlState == PostgresErrorCodes.UniqueViolation) { return (null, null); }
    }

    /// <summary>Setzt die Rechte des Schluessels (die Haken beim Verbinden). False: unbekannte App.</summary>
    public async Task<bool> SetScopesAsync(Guid id, string[] scopes, CancellationToken ct = default)
    {
        await using var cmd = db.Cmd("update ai_apps set scopes = $2 where id = $1", id, scopes);
        return await cmd.ExecuteNonQueryAsync(ct) == 1;
    }

    /// <summary>Der Besitzer der App fuer die Zugaenge ueber die KI-App (null: keiner gesetzt).</summary>
    public async Task<Guid?> OwnerOfAsync(Guid id, CancellationToken ct = default)
    {
        await using var cmd = db.Cmd("select owner_id from ai_apps where id = $1", id);
        return await cmd.ExecuteScalarAsync(ct) is Guid g ? g : null;
    }

    public async Task SetOwnerAsync(Guid id, Guid userId, CancellationToken ct = default)
    {
        await using var cmd = db.Cmd("update ai_apps set owner_id = $2 where id = $1", id, userId);
        await cmd.ExecuteNonQueryAsync(ct);
    }

    public async Task<bool> SetActiveAsync(Guid id, bool active, CancellationToken ct = default)
    {
        await using var cmd = db.Cmd("update ai_apps set active = $2 where id = $1", id, active);
        return await cmd.ExecuteNonQueryAsync(ct) == 1;
    }

    /// <summary>Ein neuer Schluessel; der alte gilt sofort nicht mehr.</summary>
    public async Task<string?> RotateKeyAsync(Guid id, CancellationToken ct = default)
    {
        var key = AiRules.NewKey();
        await using var cmd = db.Cmd("update ai_apps set key_hash = $2, key_hint = $3 where id = $1", id, AiRules.HashKey(key), AiRules.KeyHint(key));
        return await cmd.ExecuteNonQueryAsync(ct) == 1 ? key : null;
    }

    /// <summary>Hash und Hinweis des Schluessels (nur fuer das Rueckgaengig nach einem Fehler beim Verbinden einer App).</summary>
    public async Task<(byte[] Hash, string Hint)?> KeyOfAsync(Guid id, CancellationToken ct = default)
    {
        await using var cmd = db.Cmd("select key_hash, key_hint from ai_apps where id = $1", id);
        await using var r = await cmd.ExecuteReaderAsync(ct);
        return await r.ReadAsync(ct) ? (r.GetFieldValue<byte[]>(0), r.GetString(1)) : null;
    }

    public async Task RestoreKeyAsync(Guid id, byte[] hash, string hint, CancellationToken ct = default)
    {
        await using var cmd = db.Cmd("update ai_apps set key_hash = $2, key_hint = $3 where id = $1", id, hash, hint);
        await cmd.ExecuteNonQueryAsync(ct);
    }

    public async Task<bool> DeleteAsync(Guid id, CancellationToken ct = default)
    {
        await using var cmd = db.Cmd("delete from ai_apps where id = $1", id);
        return await cmd.ExecuteNonQueryAsync(ct) == 1;
    }

    /// <summary>Die App zu einem Schluessel oder null. Es werden alle Hashes verglichen (gleiche Dauer fuer Treffer und Fehlschlag); eine gesperrte App ist ebenfalls eine App.</summary>
    public async Task<AiApp?> FindByKeyAsync(string key, CancellationToken ct = default)
    {
        var hash = AiRules.HashKey(key);
        await using var cmd = db.Cmd($"select key_hash, {Columns} from ai_apps");
        await using var r = await cmd.ExecuteReaderAsync(ct);
        var candidates = new List<(byte[], AiApp)>();
        while (await r.ReadAsync(ct)) candidates.Add((r.GetFieldValue<byte[]>(0), Read(r, 1)));
        return AiRules.Match(hash, candidates);
    }

    public async Task TouchAsync(Guid id, CancellationToken ct = default)
    {
        await using var cmd = db.Cmd("update ai_apps set last_used_at = $2 where id = $1", id, time.GetUtcNow());
        await cmd.ExecuteNonQueryAsync(ct);
    }
}

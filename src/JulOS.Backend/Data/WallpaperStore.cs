using Npgsql;

namespace JulOS.Backend.Data;

public sealed record WallpaperRow(string ContentType, byte[] Data, int Version);

/// <summary>Das eigene Hintergrundbild je Benutzer (Tabelle user_wallpaper, database/033_wallpaper.sql). Jede Abfrage nennt den Benutzer: ein fremdes Bild ist nicht zu bekommen.</summary>
public sealed class WallpaperStore(NpgsqlDataSource db)
{
    public async Task<WallpaperRow?> GetAsync(Guid userId, CancellationToken ct = default)
    {
        await using var cmd = db.Cmd("select content_type, data, version from user_wallpaper where user_id = $1", userId);
        await using var r = await cmd.ExecuteReaderAsync(ct);
        return await r.ReadAsync(ct) ? new WallpaperRow(r.GetString(0), (byte[])r["data"], r.GetInt32(2)) : null;
    }

    /// <summary>Ersetzt das Bild (oder legt es an) und gibt die neue Fassung zurück.</summary>
    public async Task<int> SetAsync(Guid userId, string contentType, byte[] data, CancellationToken ct = default)
    {
        await using var cmd = db.Cmd("insert into user_wallpaper (user_id, content_type, data) values ($1, $2, $3) on conflict (user_id) do update set content_type = $2, data = $3, version = user_wallpaper.version + 1, updated_at = now() returning version", userId, contentType, data);
        return Convert.ToInt32(await cmd.ExecuteScalarAsync(ct));
    }

    public async Task<bool> DeleteAsync(Guid userId, CancellationToken ct = default)
    {
        await using var cmd = db.Cmd("delete from user_wallpaper where user_id = $1", userId);
        return await cmd.ExecuteNonQueryAsync(ct) > 0;
    }
}
